using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Ingest;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using TraceFold.Media.Infrastructure.Tests.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Ingest;

/// <summary>
/// SOURCE DEFINITION ONLY, separately authorized execution required. Body-only
/// real SID/Win32, private JSON session, SQLite migrations/settings/draft/ingest,
/// directory read/copy/rename/reopen and manual/automatic scanner entry calls.
/// Uses the existing retained comic-fixtures GUID helper and PNG bytes. No Host,
/// production factory/namespace, GUI, user DB/media, process or cross-volume setup.
/// Success/failure trees stay; product cleanup is limited to exact owned children
/// and its directory write probes. No static/discovery I/O or background worker.
/// </summary>
[Trait("Effects", "OwnedNativeSqliteExplicitComicFolderVertical")]
public sealed class ExplicitComicFolderOwnedIntegrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_descendant_real_preview_confirm_import_reopen_and_repeat_scans_keep_one_whole_volume(bool explicitImportOrder)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("fixture.windows_private_session_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        string fixture = ComicFixtures.DirectoryPath(); // Fresh GUID, retained on every outcome.
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle workspace = resolver.Resolve(ComicFixtures.WorkspaceRoot());
        using IRootIdentityHandle fixtureProof = resolver.Resolve(fixture);
        Assert.True(fixtureProof.Snapshot.AncestryVerified);
        Assert.Contains(workspace.Snapshot.Identity, fixtureProof.Snapshot.AncestorIdentities);
        string root = fixtureProof.Snapshot.CanonicalPath;
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("fixture.current_sid_required");
        var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(Path.Combine(root, "control"), sid),
            resolver, Guid.NewGuid());
        await using ILegacyStartupSession session = await coordinator.BeginLegacyStartupAsync(Path.Combine(root, "data"), token);
        string data = session.StartupPaths.RootDirectory;
        string database = session.StartupPaths.DatabasePath;
        LibraryFolders folders;
        using (ILegacyCreatedRootUse inbox = await session.CreateContainedRootAsync(data, "inbox", token))
        using (ILegacyCreatedRootUse library = await session.CreateContainedRootAsync(data, "library", token))
            folders = new LibraryFolders(inbox.Root.CanonicalPath, library.Root.CanonicalPath,
                session.StartupPaths.DefaultWorkDirectory);

        var factory = new ContextFactory(database);
        var settingsStore = new EfDirectorySettingsStore(factory);
        var directoryReader = new DirectoryComicSourceReader();
        var sourceReader = new ComicSourceReader(new CbzArchiveReader(), directoryReader);
        var ingestStore = new EfIngestStore(factory, comicSourceReader: sourceReader);
        var hasher = new Sha256FileHasher();
        var storage = new ControlledMediaStorage(hasher, resolver);
        var activity = new InboxActivityNotifier();
        var exclusive = new InboxExclusiveWorkGate();
        var mediaOperations = new MediaOperationCoordinator();
        var settings = new DirectorySettingsService(new LocalDirectoryProbe(), settingsStore,
            currentLibraryRootRoleBinder: Assert.IsAssignableFrom<ICurrentLibraryRootRoleBinder>(session));
        var cleanup = new IngestCleanupService(ingestStore, storage, NullLogger<IngestCleanupService>.Instance);
        var execution = new IngestExecutionService(ingestStore, storage, cleanup, new NoOpIngestFaultInjector(),
            NullLogger<IngestExecutionService>.Instance, new TestIngestLifecycleUseGate(), activity, storage);
        var service = new ExplicitComicFolderImportService(ComicDirectoryStager.ForLegacyLibraryIncoming(session,
                directoryReader, folders.LibraryDirectory, resolver),
            directoryReader, settings, execution, ingestStore, ingestStore, mediaOperations, exclusive, resolver,
            legacyWriterSession: session);
        var scanner = new ScanInboxService(new LocalInboxFileCatalog(),
            new CandidateGroupingService([new DirectMediaGroupingRule(), new Mp4M4aGroupingRule()]), settings,
            new EfInboxScanStore(factory), activity, TimeProvider.System, new TestLifetime(token),
            NullLogger<ScanInboxService>.Instance, exclusiveWork: exclusive);
        var availability = new LocalLibraryAvailabilityProbe();
        string[] importOrder = ["10.png", "2.png"]; // Deliberately differs from natural filename order.
        IReadOnlyList<string>? requestedOrder = explicitImportOrder ? importOrder : null;
        ComicOrderKind initialOrderKind = explicitImportOrder ? ComicOrderKind.Source : ComicOrderKind.Natural;
        ComicSourceManifest original;
        Guid assetId;
        Guid ingestId;
        string source;
        string published;
        byte[] png = ComicFixtures.Png();
        byte[] note = Encoding.UTF8.GetBytes("retain the complete selected directory, including non-page inventory");

        // The real session is admitted before the first target DB/settings/probe write.
        using (ILegacyWriterUse io = await session.BeginUseAsync([data], token))
        {
            using (var ownedDatabase = new FileStream(database, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            await using (MediaDesktopDbContext context = await factory.CreateDbContextAsync(token))
                await context.Database.MigrateAsync(token);
            await settingsStore.SaveAsync(folders, token);
            Assert.True((await settings.ValidateAsync(folders, token)).Succeeded);
            using ILegacyCreatedRootUse sourceUse = await session.CreateContainedRootAsync(folders.InboxDirectory,
                "selected-volume", token);
            source = sourceUse.Root.CanonicalPath;
            Directory.CreateDirectory(Path.Combine(source, "empty"));
            await WriteNewAsync(Path.Combine(source, "10.png"), png, token);
            await WriteNewAsync(Path.Combine(source, "2.png"), png, token);
            await WriteNewAsync(Path.Combine(source, "notes.txt"), note, token);
            File.SetLastWriteTimeUtc(Path.Combine(source, "10.png"), new DateTime(2022, 3, 4, 5, 6, 7, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(source, "2.png"), new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc));
            original = await directoryReader.IndexOriginalAsync(source, requestedOrder, token);
            IReadOnlyList<ComicDirectoryFile> inventory =
                Assert.IsAssignableFrom<IReadOnlyList<ComicDirectoryFile>>(original.DirectoryFiles);
            Assert.Equal(2, original.PageTimes.Count);
            Assert.Equal(importOrder, original.Pages.Select(page => page.RelativePath).ToArray());

            IExplicitComicFolderImportService api = service;
            ExplicitComicFolderPreview preview = explicitImportOrder
                ? await api.PreviewFolderAsync(source, importOrder, token)
                : await api.PreviewFolderAsync(source, token); // Exercise the actual default-null DIM entry.
            Assert.Equal(ComicSourceKind.ImageDirectory, preview.SourceKind);
            Assert.Equal(2, preview.PageCount);
            Assert.True(preview.TargetAvailable);
            Assert.Equal(explicitImportOrder, preview.InitialDisplayUsesManifestOrder);
            Assert.Equal(importOrder, preview.Manifest.Pages.Select(page => page.RelativePath).ToArray());
            Assert.Equal(original.SourceSha256, preview.SourceSha256);
            Assert.Equal(original.PageTimes.OrderBy(pair => pair.Key).ToArray(),
                preview.Manifest.PageTimes.OrderBy(pair => pair.Key).ToArray());
            Assert.Empty(await factory.ReadAssetIdsAsync(token)); // Preview is not an import.
            ExplicitComicFolderImportResult imported = await service.ImportPreviewAsync(preview,
                new ExplicitComicFolderImportConfirmation(preview.ReviewFingerprint, "whole-volume", ConfirmImport: true), token);
            Assert.Equal(ExplicitComicFolderImportOutcome.Completed, imported.Outcome);
            Assert.Null(imported.ErrorCode);
            assetId = Assert.IsType<Guid>(imported.AssetId);
            ingestId = Assert.IsType<Guid>(imported.OperationId);
            Assert.NotEqual(Guid.Empty, assetId);
            Assert.NotEqual(Guid.Empty, ingestId);
            published = Path.Combine(folders.LibraryDirectory, imported.TargetFilename);
            Assert.True(Directory.Exists(published));
            ComicSourceManifest target = await directoryReader.IndexAsync(published, importOrder, token);
            Assert.Equal(original.SourceSha256, target.SourceSha256);
            Assert.Equal(original.DirectoryFiles, target.DirectoryFiles);
            Assert.Equal(original.Directories, target.Directories);
            Assert.Equal(original.Pages, target.Pages);
            Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(source, "10.png"), token));
            Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(source, "2.png"), token));
            Assert.Equal(note, await File.ReadAllBytesAsync(Path.Combine(source, "notes.txt"), token));
            Assert.Equal(Assert.Single(inventory, file => file.RelativePath == "10.png").ContentSha256,
                await hasher.ComputeSha256Async(Path.Combine(source, "10.png"), token));

            AssertDatabaseWritersClosed(database);
            ComicVolumeState reopened = Assert.IsType<ComicVolumeState>(await new EfComicReadingStore(factory,
                new ComicLibraryBinding(database, folders.LibraryDirectory), sourceReader: sourceReader).LoadAsync(assetId, token));
            AssertVolume(reopened, original, importOrder, initialOrderKind);
            var binding = new ComicLibraryBinding(database, folders.LibraryDirectory);
            var reading = new ComicReadingService(new EfComicReadingStore(factory, binding, sourceReader: sourceReader),
                new LibraryComicPageSource(binding, sourceReader));
            ComicVolumeState sourceMode = await AssertModeSwitchCasAndProgressAsync(reading, reopened, original, importOrder, token);
            // This is the real top-level scanner contract, not proof of a generic
            // recursive exclusion mechanism or an additional persistent exclusion table.
            foreach (ScanTrigger trigger in new[] { ScanTrigger.Manual, ScanTrigger.Automatic, ScanTrigger.Manual, ScanTrigger.Automatic })
            {
                ScanResult scanned = await scanner.ScanAsync(trigger, token);
                Assert.Equal(ScanOutcome.Completed, scanned.Outcome);
                Assert.Equal(0, scanned.ObservedFiles);
                Assert.Equal(0, scanned.CreatedItems);
                await AssertSinglePersistedVolumeAsync(factory, assetId, ingestId, explicitImportOrder, session.Reference, token);
            }
            Assert.Equal(LibraryAssetAvailability.Available,
                Assert.Single(await availability.ProbeAsync(folders.LibraryDirectory,
                    [new LibraryAvailabilityEntry(reopened.LibraryRelativePath, LibraryAssetEntryKind.ImageDirectory)], token)));
            ComicVolumeState reopenedAgain = Assert.IsType<ComicVolumeState>(await new EfComicReadingStore(
                new ContextFactory(database), new ComicLibraryBinding(database, folders.LibraryDirectory),
                sourceReader: sourceReader).LoadAsync(assetId, token));
            AssertVolume(reopenedAgain, original, importOrder, ComicOrderKind.Source);
            Assert.Equal(sourceMode.Progress, reopenedAgain.Progress);
            Assert.Equal(sourceMode.OrderVersion, reopenedAgain.OrderVersion);
            ComicSourceManifest originalAfter = await directoryReader.IndexOriginalAsync(source, requestedOrder, token);
            Assert.Equal(original.SourceSha256, originalAfter.SourceSha256);
            Assert.Equal(original.PageTimes.OrderBy(pair => pair.Key).ToArray(),
                originalAfter.PageTimes.OrderBy(pair => pair.Key).ToArray());
            await mediaOperations.StopAcceptingAndDrainAsync(token);
            Assert.Equal(InboxExclusiveWorkStatus.Idle, exclusive.Status);
        }
        AssertDatabaseWritersClosed(database);
        SpaceRegistryDocument beforeDrain = SpaceRegistryCodec.Deserialize(File.ReadAllBytes(Path.Combine(root, "control", "spaces-registry.json")));
        WriterSessionRegistration live = Assert.Single(beforeDrain.WriterSessions);
        Assert.Equal(session.Reference, live.Reference);
        WriterRootRegistration operation = Assert.Single(live.Roots,
            candidate => candidate.OperationId != Guid.Empty && candidate.Purpose != WriterRootPurpose.General);
        Assert.NotEqual(ingestId, operation.OperationId); // Stage and ingest identities have separate semantics.
        Assert.False(operation.IsProspective);
        Assert.True(WriterRootReservation.PurposeMatchesOwner(operation.Purpose, WriterOwnerKind.Legacy));
        using (IRootIdentityHandle actualOperation = resolver.Resolve(operation.AnchorPath))
            Assert.Equal(operation.AnchorIdentity, actualOperation.Snapshot.Identity);
        await session.CompleteDrainAsync(token);
        Assert.Empty(SpaceRegistryCodec.Deserialize(File.ReadAllBytes(Path.Combine(root, "control", "spaces-registry.json"))).WriterSessions);
        await using var finalRead = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await finalRead.OpenAsync(token);
        await using var count = finalRead.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM media_assets";
        Assert.Equal(1L, Assert.IsType<long>(await count.ExecuteScalarAsync(token)));
        Assert.True(Directory.Exists(source));
        Assert.True(Directory.Exists(published));
        // Keep the DB, originals, target, outer operation directory and control-plane evidence.
    }

    private static void AssertVolume(ComicVolumeState state, ComicSourceManifest original, string[] importOrder,
        ComicOrderKind expectedOrderKind)
    {
        Assert.Equal(ComicVolumeStatus.Active, state.Status);
        Assert.Equal(ComicSourceKind.ImageDirectory, state.SourceKind);
        Assert.Equal(original.SourceSha256, state.SourceManifest.SourceSha256);
        Assert.Equal(importOrder, state.SourceManifest.Pages.Select(page => page.RelativePath).ToArray());
        Assert.Equal(expectedOrderKind, state.OrderKind);
        Guid[] displayIds = expectedOrderKind == ComicOrderKind.Source
            ? original.Pages.Select(page => page.PageId).ToArray() : original.NaturalPageIds.ToArray();
        Assert.Equal(displayIds, state.DisplayPageIds.ToArray());
        Dictionary<Guid, string> names = original.Pages.ToDictionary(page => page.PageId, page => page.RelativePath);
        string[] expectedDisplayNames = expectedOrderKind == ComicOrderKind.Source ? importOrder : ["2.png", "10.png"];
        Assert.Equal(expectedDisplayNames, state.DisplayPageIds.Select(id => names[id]).ToArray());
        Assert.Equal(original.PageTimes.OrderBy(pair => pair.Key).ToArray(),
            state.SourceManifest.PageTimes.OrderBy(pair => pair.Key).ToArray());
    }

    private static async Task<ComicVolumeState> AssertModeSwitchCasAndProgressAsync(ComicReadingService reading,
        ComicVolumeState initial, ComicSourceManifest original, string[] importOrder, CancellationToken token)
    {
        Guid progressPage = initial.DisplayPageIds[0];
        ComicWriteResult progress = await reading.SetProgressAsync(initial.AssetId, initial.SourceVersionId,
            original.SourceSha256, initial.Progress.Version, progressPage, 0.25, completed: false, cancellationToken: token);
        Assert.Equal(ComicWriteStatus.Applied, progress.Status);
        ComicVolumeState current = Assert.IsType<ComicVolumeState>(progress.State);
        Assert.Equal(initial.Progress.Version + 1, current.Progress.Version);
        Assert.Equal(progressPage, current.Progress.CurrentPageId);
        Assert.Equal(0.25, current.Progress.PageOffset);
        ComicProgress preservedProgress = current.Progress;
        if (initial.OrderKind == ComicOrderKind.Source)
        {
            ComicWriteResult natural = await reading.SetNaturalOrderAsync(current.AssetId, current.SourceVersionId,
                original.SourceSha256, current.OrderVersion, token);
            Assert.Equal(ComicWriteStatus.Applied, natural.Status);
            current = Assert.IsType<ComicVolumeState>(natural.State);
            AssertVolume(current, original, importOrder, ComicOrderKind.Natural);
            Assert.Equal(preservedProgress, current.Progress);
        }
        ComicWriteResult source = await reading.SetSourceOrderAsync(current.AssetId, current.SourceVersionId,
            original.SourceSha256, current.OrderVersion, token);
        Assert.Equal(ComicWriteStatus.Applied, source.Status);
        ComicVolumeState selected = Assert.IsType<ComicVolumeState>(source.State);
        AssertVolume(selected, original, importOrder, ComicOrderKind.Source);
        Assert.Equal(preservedProgress, selected.Progress);
        Assert.True(selected.OrderVersion > initial.OrderVersion);
        ComicWriteResult stale = await reading.SetNaturalOrderAsync(selected.AssetId, selected.SourceVersionId,
            original.SourceSha256, initial.OrderVersion, token);
        Assert.Equal(ComicWriteStatus.VersionConflict, stale.Status);
        ComicVolumeState unchanged = Assert.IsType<ComicVolumeState>(await reading.LoadAsync(selected.AssetId, token));
        AssertVolume(unchanged, original, importOrder, ComicOrderKind.Source);
        Assert.Equal(selected.OrderVersion, unchanged.OrderVersion);
        Assert.Equal(preservedProgress, unchanged.Progress);
        return unchanged;
    }

    private static async Task AssertSinglePersistedVolumeAsync(ContextFactory factory, Guid assetId, Guid ingestId,
        bool explicitImportOrder, WriterSessionReference expectedSession, CancellationToken token)
    {
        await using MediaDesktopDbContext context = await factory.CreateDbContextAsync(token);
        MediaAssetRow asset = Assert.Single(await context.MediaAssets.AsNoTracking().ToArrayAsync(token));
        Assert.Equal(assetId, asset.Id);
        Assert.Equal(MediaKind.Comic, asset.MediaKind);
        Assert.Equal(1, await context.ComicVolumes.CountAsync(token));
        Assert.Equal(2, await context.ComicPages.CountAsync(token));
        Assert.Empty(await context.SourceFiles.AsNoTracking().ToArrayAsync(token)); // No imported loose-page candidates.
        InboxItemRow draft = Assert.Single(await context.InboxItems.AsNoTracking().ToArrayAsync(token));
        Assert.Equal(ExplicitComicFolderImportIdentity.GroupingRule, draft.GroupingRule);
        IngestOperationRow operation = Assert.Single(await context.IngestOperations.AsNoTracking().ToArrayAsync(token));
        Assert.Equal(ingestId, operation.Id);
        Assert.Equal(IngestOperationStage.Completed, operation.Stage);
        using JsonDocument metadata = JsonDocument.Parse(operation.MetadataSnapshotJson);
        string intentJson = metadata.RootElement.GetProperty("ExplicitComicFolderImportIntentJson").GetString()
            ?? throw new InvalidOperationException("fixture.explicit_intent_missing");
        ExplicitComicFolderImportIntent intent = Assert.IsType<ExplicitComicFolderImportIntent>(
            JsonSerializer.Deserialize<ExplicitComicFolderImportIntent>(intentJson));
        Assert.Equal(explicitImportOrder, intent.InitialDisplayUsesManifestOrder);
        Assert.Equal(WriterOwnerKind.Legacy, intent.SessionKind);
        Assert.Equal(expectedSession.LegacyOwnerInstanceId!.Value.Value, intent.LegacyOwnerInstanceId);
        Assert.Equal(expectedSession.LeaseId, intent.LegacyLeaseId);
        Assert.Equal(expectedSession.ProcessEpoch, intent.ProcessEpoch);
        Assert.Null(intent.ManagedSpaceId);
        Assert.Null(intent.ManagedClaimId);
        Assert.Null(intent.ManagedDataRootIdentity);
    }

    private static void AssertDatabaseWritersClosed(string database)
    {
        using var exclusive = new FileStream(database, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, token);
    }

    private sealed class TestLifetime(CancellationToken token) : IApplicationLifetimeToken
    { public CancellationToken ApplicationStopping => token; } // Token plumbing only, not a fake scanner/store.

    private sealed class ContextFactory(string database) : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
                { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()).Options);
        public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(CreateDbContext()); }
        public async Task<Guid[]> ReadAssetIdsAsync(CancellationToken token)
        {
            await using MediaDesktopDbContext context = await CreateDbContextAsync(token);
            return await context.MediaAssets.Select(asset => asset.Id).ToArrayAsync(token);
        }
    }
}
