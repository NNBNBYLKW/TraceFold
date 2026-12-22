using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Comics;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class ComicSourceCommitAndPublishTests
{
    private const string FirstHash =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string SecondHash =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string NoteHash =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";

    [Fact]
    public async Task Typed_directory_commit_uses_explicit_manifest_not_cbz_reader()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid inboxId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            displayName: "Comic folder");
        using TestDirectory fixture = TestDirectory.Create();
        string staged = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "staged")).FullName;
        ComicSourceManifest manifest = CreateManifest();
        Guid stageOperationId = Guid.NewGuid();
        var sourceReader = new FixedComicSourceReader(manifest);
        var store = new EfIngestStore(
            database.CreateContextFactory(),
            new ThrowingArchiveReader(),
            sourceReader);
        IngestCandidate candidate =
            (await store.LoadCandidateAsync(inboxId, token))!;
        var preparation = new IngestPreparation(
            inboxId,
            MediaKind.Comic,
            staged,
            manifest.SourceLength,
            DateTimeOffset.Parse("2026-10-26T00:00:00Z"),
            manifest.SourceSha256,
            "folder-volume",
            candidate.Metadata.DisplayName,
            candidate.Metadata.AuthorIds,
            candidate.Metadata.SeriesId,
            candidate.Metadata.TagIds,
            candidate.MetadataVersion,
            new PreparedIngestInput(
                IngestCleanupKind.InboxSource,
                staged,
                manifest.SourceLength,
                DateTimeOffset.Parse("2026-10-26T00:00:00Z"),
                manifest.SourceSha256,
                []),
            manifest,
            stageOperationId);
        IngestOperationRecord operation = await store.CreateAsync(
            preparation,
            IngestExecutionPlan.Create("folder-volume"),
            token);
        var committed = new CommittedComicSource(
            stageOperationId,
            staged,
            "folder-volume",
            manifest);
        await store.MarkStagedAsync(
            operation.Id,
            new StagedFile(
                staged,
                manifest.SourceLength,
                manifest.SourceSha256),
            token);
        await store.MarkFileCommittedAsync(
            operation.Id,
            committed.AsCommittedFile(),
            token);

        Guid assetId = await store.CommitComicSourceAsync(
            operation.Id,
            committed,
            token);

        Assert.Equal(ComicSourceKind.ImageDirectory, sourceReader.LastKind);
        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(token);
        ComicSourceVersionRow version = await context.ComicSourceVersions
            .AsNoTracking()
            .AsSplitQuery()
            .Include(value => value.Pages)
            .Include(value => value.SourceFiles)
            .Include(value => value.SourceDirectories)
            .Include(value => value.Progress)
            .Include(value => value.Bookmarks)
            .Include(value => value.OrderSnapshots)
            .SingleAsync(value => value.ComicAssetId == assetId, token);
        ComicSourceVersionState state = ComicReadingStateMapper.MapVersion(
            version,
            version.OrderSnapshots.Single(value =>
                value.Id == version.CurrentOrderSnapshotId));

        Assert.Empty(state.Issues);
        Assert.Equal(ComicSourceKind.ImageDirectory, state.SourceKind);
        Assert.Equal(
            manifest.DirectoryFiles!.Select(file => (
                file.RelativePath,
                file.ContentLength,
                file.ContentSha256)),
            state.SourceManifest!.DirectoryFiles!.Select(file => (
                file.RelativePath,
                file.ContentLength,
                file.ContentSha256)));
        Assert.Equal(
            manifest.GetPageTime(manifest.Pages[0].PageId),
            state.SourceManifest.GetPageTime(
                manifest.Pages[0].PageId));
        Assert.Equal(
            0L,
            await database.ScalarAsync<long>(
                "SELECT count(*) FROM ingest_cleanup_entries"));
    }

    [Fact]
    public async Task Created_operation_persists_import_intent_and_pre_copy_stage_facts()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid inboxId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            displayName: "Comic folder");
        using TestDirectory fixture = TestDirectory.Create();
        ComicSourceManifest manifest = CreateManifest();
        Guid stageOperationId = Guid.NewGuid();
        string source =
            Path.Combine(fixture.Path, "source");
        string stageRoot = Path.Combine(
            fixture.Path,
            $".tracefold-work-{stageOperationId:N}");
        string payload = Path.Combine(
            stageRoot,
            "directory-payload");
        RootIdentity sourceIdentity = new(
            1,
            new string('1', 32));
        RootIdentity libraryIdentity = new(
            2,
            new string('2', 32));
        RootIdentity stageIdentity = new(
            3,
            new string('3', 32));
        RootIdentity payloadIdentity = new(
            4,
            new string('4', 32));
        WriterSessionReference session =
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(
                    Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid());
        var intent = new ExplicitComicFolderImportIntent(
            source,
            sourceIdentity,
            Path.Combine(fixture.Path, "library"),
            libraryIdentity,
            "folder-volume",
            new string('A', 64),
            session.Kind,
            session.LegacyOwnerInstanceId?.Value,
            session.ManagedSpaceId?.Value,
            session.ProcessEpoch,
            session.LeaseId,
            ManagedClaimId: null,
            ManagedDataRootIdentity: null);
        var preparation = new IngestPreparation(
            inboxId,
            MediaKind.Comic,
            source,
            manifest.SourceLength,
            DateTimeOffset.Parse("2026-10-26T00:00:00Z"),
            manifest.SourceSha256,
            "folder-volume",
            "Comic folder",
            [],
            null,
            [],
            0,
            new PreparedIngestInput(
                IngestCleanupKind.ProcessingOutput,
                source,
                manifest.SourceLength,
                DateTimeOffset.Parse(
                    "2026-10-26T00:00:00Z"),
                manifest.SourceSha256,
                []),
            manifest,
            ExplicitImportIntent: intent);
        var store = new EfIngestStore(
            database.CreateContextFactory(),
            new ThrowingArchiveReader(),
            new FixedComicSourceReader(manifest));
        IngestOperationRecord created = await store.CreateAsync(
            preparation,
            IngestExecutionPlan.Create(
                "folder-volume"),
            token);
        var registration =
            new ComicSourcePreCopyRegistration(
                stageOperationId,
                ComicSourceStagingKind.TemporaryWork,
                stageRoot,
                stageIdentity,
                payload,
                payloadIdentity,
                manifest,
                created.Id);

        await store.AssignComicSourceStagingAsync(
            created.Id,
            registration,
            token);
        IngestOperationRecord actual =
            Assert.IsType<IngestOperationRecord>(
                await store.FindActiveAsync(
                    inboxId,
                    token));

        Assert.Equal(intent, actual.ExplicitImportIntent);
        ComicSourcePreCopyRegistration stage =
            Assert.IsType<ComicSourcePreCopyRegistration>(
                actual.PreCopyRegistration);
        Assert.Equal(
            stageOperationId,
            stage.StageOperationId);
        Assert.Equal(
            ComicSourceStagingKind.TemporaryWork,
            stage.StagingKind);
        Assert.Equal(stageRoot, stage.StageRootPath);
        Assert.Equal(payload, stage.PayloadPath);
        Assert.Equal(stageIdentity, stage.StageRootIdentity);
        Assert.Equal(payloadIdentity, stage.PayloadIdentity);
    }

    [Fact]
    public async Task Controlled_publish_moves_directory_and_keeps_original_time_facts()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string inbox = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "inbox")).FullName;
        string library = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "library")).FullName;
        string work = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "work")).FullName;
        string source = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "source")).FullName;
        Guid stageOperationId = Guid.NewGuid();
        string operationRoot = Directory.CreateDirectory(
            Path.Combine(
                work,
                $".tracefold-work-{stageOperationId:N}")).FullName;
        string image = Path.Combine(source, "1.png");
        await File.WriteAllBytesAsync(image, ComicFixtures.Png(), token);
        DateTime originalWriteTimeUtc =
            new(2026, 10, 20, 10, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(image, originalWriteTimeUtc);
        var reader = new DirectoryComicSourceReader();
        ComicSourceManifest expected =
            await reader.IndexOriginalAsync(source, null, token);
        RootIdentitySnapshot root;
        using (IRootIdentityHandle handle =
            new Win32RootIdentityResolver().Resolve(operationRoot))
        {
            root = handle.Snapshot;
        }

        var operation = new TestManagedOperation(stageOperationId, root);
        var stager = ComicDirectoryStager.ForManaged(
            new FixedManagedOperations(operation),
            reader);
        await using ComicDirectoryStagingLease lease =
            await stager.StageAsync(
                new ComicSourceLocation(
                    ComicSourceKind.ImageDirectory,
                    source,
                    ExpectedSourceSha256: expected.SourceSha256,
                    ExpectedSourceLength: expected.SourceLength,
                    ImportPageOrder: expected.Pages
                        .Select(page => page.RelativePath)
                        .ToArray(),
                    TimeCapture: ComicSourceTimeCapture.None),
                expected,
                token);
        var storage = new ControlledMediaStorage(new NoOpHasher());
        var folders = new LibraryFolders(inbox, library, work);
        Guid ingestOperationId = Guid.NewGuid();

        CommittedComicSource committed =
            await storage.PublishDirectoryAsync(
                ingestOperationId,
                folders,
                lease,
                "Imported volume",
                token);

        Assert.False(Directory.Exists(lease.PayloadPath));
        Assert.True(Directory.Exists(committed.FullPath));
        Assert.True(File.Exists(image));
        Assert.Same(expected, committed.ExpectedManifest);
        ComicSourceManifest reopened = await reader.IndexAsync(
            committed.FullPath,
            expected.Pages
                .Select(page => page.RelativePath)
                .ToArray(),
            token);
        Assert.Equal(expected.SourceSha256, reopened.SourceSha256);
        Assert.Equal(expected.SourceLength, reopened.SourceLength);
        Assert.Equal(expected.Pages, reopened.Pages);
        Assert.Equal(expected.DirectoryFiles, reopened.DirectoryFiles);
        Assert.Equal(expected.Directories, reopened.Directories);
        Assert.Equal(
            expected.GetPageTime(expected.Pages[0].PageId),
            committed.ExpectedManifest.GetPageTime(
                expected.Pages[0].PageId));
    }

    private static ComicSourceManifest CreateManifest()
    {
        Guid firstPageId =
            ComicDirectoryIdentity.PageId("1.png", FirstHash);
        Guid secondPageId =
            ComicDirectoryIdentity.PageId("2.png", SecondHash);
        ComicContentPage[] pages =
        [
            new(
                firstPageId,
                "1.png",
                0,
                ComicImageFormat.Png,
                100,
                FirstHash,
                20,
                30,
                null),
            new(
                secondPageId,
                "2.png",
                1,
                ComicImageFormat.Png,
                120,
                SecondHash,
                20,
                30,
                null)
        ];
        return ComicSourceManifest.FromDirectory(
            [
                new ComicDirectoryFile("1.png", 100, FirstHash),
                new ComicDirectoryFile("2.png", 120, SecondHash),
                new ComicDirectoryFile("notes.txt", 9, NoteHash)
            ],
            ["empty"],
            pages,
            new Dictionary<Guid, ComicSourceTimeFacts>
            {
                [firstPageId] =
                    ComicSourceTimeFacts.FromOriginalDirectoryUtc(
                        DateTime.SpecifyKind(
                            new DateTime(2026, 10, 20, 10, 0, 0),
                            DateTimeKind.Utc)),
                [secondPageId] =
                    ComicSourceTimeFacts.FromOriginalDirectoryUtc(
                        DateTime.SpecifyKind(
                            new DateTime(2026, 10, 20, 11, 0, 0),
                            DateTimeKind.Utc))
            });
    }

    private sealed class FixedComicSourceReader(
        ComicSourceManifest expected) : IComicSourceReader
    {
        public ComicSourceKind? LastKind { get; private set; }

        public Task<ComicSourceManifest> IndexAsync(
            ComicSourceLocation source,
            CancellationToken cancellationToken)
        {
            LastKind = source.Kind;
            return Task.FromResult(expected);
        }

        public Task<IComicSourceSession> OpenAsync(
            ComicSourceLocation source,
            ComicSourceManifest expectedManifest,
            CancellationToken cancellationToken) =>
            Task.FromException<IComicSourceSession>(
                new NotSupportedException());
    }

    private sealed class ThrowingArchiveReader : ICbzArchiveReader
    {
        public Task<ComicArchiveManifest> IndexAsync(
            string fullPath,
            string expectedSourceSha256,
            long expectedLength,
            CancellationToken cancellationToken) =>
            Task.FromException<ComicArchiveManifest>(
                new InvalidOperationException(
                    "Directory commit must not call the CBZ reader."));

        public Task<IComicPageSession> OpenAsync(
            string fullPath,
            ComicArchiveManifest expectedManifest,
            CancellationToken cancellationToken) =>
            Task.FromException<IComicPageSession>(
                new NotSupportedException());
    }

    private sealed class NoOpHasher : IFileHasher
    {
        public Task<string> ComputeSha256Async(
            string path,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                "0000000000000000000000000000000000000000000000000000000000000000");
    }

    private sealed class FixedManagedOperations(
        TestManagedOperation operation) : IManagedSpaceOperations
    {
        public ValueTask<IManagedSpaceOperation>
            CreateOwnedWorkRootAsync(
                ManagedWorkRootPurpose purpose,
                CancellationToken cancellationToken)
        {
            if (purpose != ManagedWorkRootPurpose.TemporaryWork)
                throw new InvalidOperationException(
                    "The test stager requested another work purpose.");
            return ValueTask.FromResult<IManagedSpaceOperation>(
                operation);
        }

        public ValueTask<IManagedSpaceOperation>
            CreateOwnedBackupRootAsync(
                string existingDestinationParent,
                CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "The test stager requested a backup root.");
    }

    private sealed class TestManagedOperation(
        Guid operationId,
        RootIdentitySnapshot root) : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = operationId;
        public ManagedWorkRootPurpose Purpose =>
            ManagedWorkRootPurpose.TemporaryWork;
        public RootIdentitySnapshot Root => Disposed
            ? throw new ObjectDisposedException(
                nameof(IManagedSpaceOperation))
            : root;
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
