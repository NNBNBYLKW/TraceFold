using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

[Trait("Effects", "OwnedNativeFilesystemSqlite")]
public sealed class SoftwareCatalogBackupRestorePersistenceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Metadata_backup_restore_preserves_catalog_and_terminal_launch_history()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-catalog-restore-");
        try
        {
            string root = fixture.FullName;
            string spacesParent = Path.Combine(root, "spaces");
            string backupParent = Path.Combine(root, "backups");
            string restoreParent = Path.Combine(root, "restore");
            string namespaceDirectory = Path.Combine(root, "registry");
            Directory.CreateDirectory(spacesParent);
            Directory.CreateDirectory(backupParent);
            Directory.CreateDirectory(restoreParent);

            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userScope = identity.User?.Value
                ?? throw new InvalidOperationException(
                    "The test Windows identity has no user SID.");
            var resolver = new Win32RootIdentityResolver();
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(namespaceDirectory, userScope),
                resolver,
                Guid.NewGuid());
            ManagedSpaceCreationResult source =
                await new ManagedSpaceCreationService(
                    coordinator,
                    resolver).CreateAsync(
                    new ManagedSpaceCreationRequest(
                        "Software source",
                        spacesParent,
                        "source",
                        ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
                    TestContext.Current.CancellationToken);
            Assert.True(source.Ready);
            SpaceContext sourceContext =
                await coordinator.ResolveRegisteredReadyAsync(
                    source.SpaceId,
                    TestContext.Current.CancellationToken);
            Guid directoryPackage = Guid.Parse(
                "81000000-0000-0000-0000-000000000001");
            Guid zipPackage = Guid.Parse(
                "81000000-0000-0000-0000-000000000002");
            Guid directoryImportOperation;
            Guid zipImportOperation;
            var sourceFactory = new ContextFactory(
                source.Paths.DatabasePath);

            await using (IRootClaimLease sourceLease =
                await coordinator.AcquireAsync(
                    Open(sourceContext),
                    TestContext.Current.CancellationToken))
            {
                string sourceInbox = Path.Combine(
                    sourceContext.DataRoot.CanonicalPath,
                    SpaceDescriptorContract.InboxDirectory);
                string sourceLibrary = Path.Combine(
                    sourceContext.DataRoot.CanonicalPath,
                    SpaceDescriptorContract.LibraryDirectory);
                string sourceWork = Path.Combine(
                    sourceContext.DataRoot.CanonicalPath,
                    SpaceDescriptorContract.WorkDirectory);
                await new EfDirectorySettingsStore(sourceFactory)
                    .SaveAsync(
                        new LibraryFolders(
                            sourceInbox,
                            sourceLibrary,
                            sourceWork),
                        TestContext.Current.CancellationToken);

                var importer = new EfSoftwareImportStore(
                    sourceFactory,
                    new Clock());
                directoryImportOperation = await SeedCommittedAsync(
                    importer,
                    directoryPackage,
                    withLaunchEntries: true,
                    displayName: "Registered Package (Directory)",
                    sourceKind: SoftwarePackageSourceKind.Directory);
                zipImportOperation = await SeedCommittedAsync(
                    importer,
                    zipPackage,
                    withLaunchEntries: true,
                    displayName: "Registered Package (ZIP)",
                    sourceKind: SoftwarePackageSourceKind.ZipArchive);
            }

            Assert.NotEqual(
                directoryImportOperation,
                zipImportOperation);
            var sourceImportStore = new EfSoftwareImportStore(
                sourceFactory,
                new Clock());
            SoftwareImportReceipt sourceDirectoryImport =
                Assert.IsType<SoftwareImportReceipt>(
                    await sourceImportStore.GetImportAsync(
                        directoryImportOperation,
                        TestContext.Current.CancellationToken));
            SoftwareImportReceipt sourceZipImport =
                Assert.IsType<SoftwareImportReceipt>(
                    await sourceImportStore.GetImportAsync(
                        zipImportOperation,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwarePackageSourceKind.Directory,
                sourceDirectoryImport.Staging?.Source.SourceKind);
            Assert.Equal(
                SoftwarePackageSourceKind.ZipArchive,
                sourceZipImport.Staging?.Source.SourceKind);

            var reader = new EfSoftwareLaunchCatalogReader(sourceFactory);
            SoftwareLaunchCatalogSnapshot sourceDirectory =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await reader.ReadAsync(
                        directoryPackage,
                        directoryPackage,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchCatalogSnapshot sourceZip =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await reader.ReadAsync(
                        zipPackage,
                        zipPackage,
                        TestContext.Current.CancellationToken));
            Assert.Single(sourceDirectory.LaunchEntries);
            SoftwareLaunchCatalogEntry sourceZipLaunch =
                Assert.Single(sourceZip.LaunchEntries);
            Assert.Equal(
                "bin/example.exe",
                sourceZipLaunch.RelativeFile);

            Guid directoryOlderLaunch = Guid.Parse(
                "84000000-0000-4000-8000-000000000501");
            Guid directoryNewerLaunch = Guid.Parse(
                "84000000-0000-4000-8000-000000000502");
            Guid zipLaunch = Guid.Parse(
                "84000000-0000-4000-8000-000000000503");
            var sourceHistory = new EfSoftwareLaunchLedgerStore(
                sourceFactory);
            await SeedNotStartedAsync(
                sourceHistory,
                sourceDirectory,
                directoryOlderLaunch,
                Now.AddMinutes(-30),
                Now.AddMinutes(-29));
            await SeedNotStartedAsync(
                sourceHistory,
                sourceDirectory,
                directoryNewerLaunch,
                Now.AddMinutes(-20),
                Now.AddMinutes(-19));
            await SeedNotStartedAsync(
                sourceHistory,
                sourceZip,
                zipLaunch,
                Now.AddMinutes(-10),
                Now.AddMinutes(-9));
            ISoftwareLaunchHistoryReader sourceHistoryReader =
                sourceHistory;
            SoftwareLaunchHistoryObservation sourceDirectoryHistory =
                await sourceHistoryReader.ReadRecentAsync(
                    directoryPackage,
                    directoryPackage,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            SoftwareLaunchHistoryObservation sourceZipHistory =
                await sourceHistoryReader.ReadRecentAsync(
                    zipPackage,
                    zipPackage,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            AssertNotStartedHistory(
                sourceDirectoryHistory,
                (directoryNewerLaunch, Now.AddMinutes(-20),
                    Now.AddMinutes(-19)),
                (directoryOlderLaunch, Now.AddMinutes(-30),
                    Now.AddMinutes(-29)));
            AssertNotStartedHistory(
                sourceZipHistory,
                (zipLaunch, Now.AddMinutes(-10), Now.AddMinutes(-9)));

            var backupService = new SqliteUserDataBackupService(
                rootIdentityProbe: resolver);
            UserDataBackupCreationResult backup =
                await backupService.CreateAsync(
                    new UserDataBackupCreateRequest(
                        source.Paths.DatabasePath,
                        sourceContext.DataRoot.CanonicalPath,
                        backupParent,
                        "software-catalog-d1",
                        UserDataBackupSourceSpaceState.Assigned,
                        source.SpaceId.Value.ToString("D"),
                        "desktop-tests",
                        []),
                    TestContext.Current.CancellationToken);
            UserDataBackupInspection inspection =
                await backupService.InspectAsync(
                    backup.ManifestPath,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                UserDataBackupCompleteness.CompletePersistentMetadata,
                inspection.Manifest.Completeness);

            var stager = new UserDataRestoreStager(
                backupService,
                rootIdentityProbe: resolver);
            UserDataRestorePreview staged = await stager.StageAsync(
                new UserDataRestoreStageRequest(
                    backup.ManifestPath,
                    restoreParent,
                    "software-catalog"),
                TestContext.Current.CancellationToken);
            var preparer = new UserDataRestoreNewSpacePreparer(
                coordinator,
                rootIdentityProbe: resolver);
            UserDataRestorePreparedNewSpace prepared =
                await preparer.PrepareAsync(
                    new UserDataRestoreNewSpaceRequest(
                        staged,
                        new SpaceDescriptor(
                            source.SpaceId,
                            "Software restored"),
                        spacesParent,
                        "target",
                        UserDataRestoreNewSpaceCreationMode
                            .CreateInExistingNamespace),
                    TestContext.Current.CancellationToken);
            UserDataRestoreAppliedNewSpace applied =
                await preparer.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken);
            Assert.Equal(UserDataRestoreNewSpaceState.Applied, applied.State);
            Assert.NotEqual(source.SpaceId, applied.SpaceId);

            var reopenedCoordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(namespaceDirectory, userScope),
                resolver,
                Guid.NewGuid());
            SpaceContext targetContext =
                await reopenedCoordinator.ResolveRegisteredReadyAsync(
                    applied.SpaceId,
                    TestContext.Current.CancellationToken);
            await using IRootClaimLease targetLease =
                await reopenedCoordinator.AcquireAsync(
                    Open(targetContext),
                    TestContext.Current.CancellationToken);
            var targetFactory = new ContextFactory(applied.DatabasePath);
            var restoredReader = new EfSoftwareLaunchCatalogReader(
                targetFactory);
            SoftwareLaunchCatalogSnapshot restoredDirectory =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await restoredReader.ReadAsync(
                        directoryPackage,
                        directoryPackage,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchCatalogSnapshot restoredZip =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await restoredReader.ReadAsync(
                        zipPackage,
                        zipPackage,
                        TestContext.Current.CancellationToken));

            Assert.Equal(
                sourceDirectory.PackageId,
                restoredDirectory.PackageId);
            Assert.Equal(
                sourceDirectory.MediaAssetId,
                restoredDirectory.MediaAssetId);
            Assert.True(restoredDirectory.IsActive);
            Assert.Equal(
                [
                    "assets",
                    "assets/data.txt",
                    "bin",
                    "bin/example.exe",
                    "empty"
                ],
                restoredDirectory.Manifest.Select(item =>
                    item.RelativePath));
            SoftwareLaunchCatalogEntry restoredLaunch = Assert.Single(
                restoredDirectory.LaunchEntries);
            Assert.Equal("bin/example.exe", restoredLaunch.RelativeFile);
            Assert.Equal("bin", restoredLaunch.RelativeWorkingDirectory);
            SoftwareLaunchCatalogEntry restoredZipLaunch =
                Assert.Single(restoredZip.LaunchEntries);
            Assert.Equal(
                "bin/example.exe",
                restoredZipLaunch.RelativeFile);
            Assert.Equal(
                sourceZip.PackageId,
                restoredZip.PackageId);

            var restoredLedger =
                new EfSoftwareLaunchLedgerStore(targetFactory);
            ISoftwareLaunchHistoryReader restoredHistory =
                restoredLedger;
            var restoredImportStore = new EfSoftwareImportStore(
                targetFactory,
                new Clock());
            SoftwareImportReceipt restoredDirectoryImport =
                Assert.IsType<SoftwareImportReceipt>(
                    await restoredImportStore.GetImportAsync(
                        directoryImportOperation,
                        TestContext.Current.CancellationToken));
            SoftwareImportReceipt restoredZipImport =
                Assert.IsType<SoftwareImportReceipt>(
                    await restoredImportStore.GetImportAsync(
                        zipImportOperation,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwarePackageSourceKind.Directory,
                restoredDirectoryImport.Staging?.Source.SourceKind);
            Assert.Equal(
                SoftwarePackageSourceKind.ZipArchive,
                restoredZipImport.Staging?.Source.SourceKind);
            Assert.Equal(
                directoryPackage,
                restoredDirectoryImport.PackageId);
            Assert.Equal(
                zipPackage,
                restoredZipImport.PackageId);
            SoftwareLaunchHistoryObservation restoredDirectoryHistory =
                await restoredHistory.ReadRecentAsync(
                    directoryPackage,
                    directoryPackage,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            SoftwareLaunchHistoryObservation restoredZipHistory =
                await restoredHistory.ReadRecentAsync(
                    zipPackage,
                    zipPackage,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            AssertNotStartedHistory(
                restoredDirectoryHistory,
                (directoryNewerLaunch, Now.AddMinutes(-20),
                    Now.AddMinutes(-19)),
                (directoryOlderLaunch, Now.AddMinutes(-30),
                    Now.AddMinutes(-29)));
            AssertNotStartedHistory(
                restoredZipHistory,
                (zipLaunch, Now.AddMinutes(-10), Now.AddMinutes(-9)));
            Assert.DoesNotContain(
                zipLaunch,
                restoredDirectoryHistory.Entries.Select(
                    entry => entry.LaunchId));
            Assert.DoesNotContain(
                restoredZipHistory.Entries,
                entry =>
                    entry.LaunchId == directoryNewerLaunch
                    || entry.LaunchId == directoryOlderLaunch);

            var reopenedTargetReader =
                new EfSoftwareLaunchCatalogReader(
                    new ContextFactory(applied.DatabasePath));
            SoftwareLaunchCatalogSnapshot reopenedDirectory =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await reopenedTargetReader.ReadAsync(
                        directoryPackage,
                        directoryPackage,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                restoredDirectory.PackageId,
                reopenedDirectory.PackageId);
            Assert.Single(reopenedDirectory.LaunchEntries);

            ISoftwareLaunchHistoryReader reopenedHistory =
                new EfSoftwareLaunchLedgerStore(
                    new ContextFactory(applied.DatabasePath));
            var reopenedImportStore = new EfSoftwareImportStore(
                new ContextFactory(applied.DatabasePath),
                new Clock());
            SoftwareImportReceipt reopenedDirectoryImport =
                Assert.IsType<SoftwareImportReceipt>(
                    await reopenedImportStore.GetImportAsync(
                        directoryImportOperation,
                        TestContext.Current.CancellationToken));
            SoftwareImportReceipt reopenedZipImport =
                Assert.IsType<SoftwareImportReceipt>(
                    await reopenedImportStore.GetImportAsync(
                        zipImportOperation,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwarePackageSourceKind.Directory,
                reopenedDirectoryImport.Staging?.Source.SourceKind);
            Assert.Equal(
                SoftwarePackageSourceKind.ZipArchive,
                reopenedZipImport.Staging?.Source.SourceKind);
            SoftwareLaunchHistoryObservation reopenedDirectoryHistory =
                await reopenedHistory.ReadRecentAsync(
                    directoryPackage,
                    directoryPackage,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            SoftwareLaunchHistoryObservation reopenedZipHistory =
                await reopenedHistory.ReadRecentAsync(
                    zipPackage,
                    zipPackage,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            AssertNotStartedHistory(
                reopenedDirectoryHistory,
                (directoryNewerLaunch, Now.AddMinutes(-20),
                    Now.AddMinutes(-19)),
                (directoryOlderLaunch, Now.AddMinutes(-30),
                    Now.AddMinutes(-29)));
            AssertNotStartedHistory(
                reopenedZipHistory,
                (zipLaunch, Now.AddMinutes(-10), Now.AddMinutes(-9)));
            Assert.DoesNotContain(
                zipLaunch,
                reopenedDirectoryHistory.Entries.Select(
                    entry => entry.LaunchId));
            Assert.DoesNotContain(
                reopenedZipHistory.Entries,
                entry => entry.LaunchId == directoryNewerLaunch
                    || entry.LaunchId == directoryOlderLaunch);

            var sourceAfterRestore =
                new EfSoftwareLaunchCatalogReader(
                    new ContextFactory(source.Paths.DatabasePath));
            SoftwareLaunchCatalogSnapshot sourceStillIndependent =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await sourceAfterRestore.ReadAsync(
                        directoryPackage,
                        directoryPackage,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                sourceDirectory.PackageId,
                sourceStillIndependent.PackageId);
            ISoftwareLaunchHistoryReader sourceAfterRestoreHistory =
                new EfSoftwareLaunchLedgerStore(
                    new ContextFactory(
                        source.Paths.DatabasePath));
            SoftwareLaunchHistoryObservation sourceUnchangedHistory =
                await sourceAfterRestoreHistory.ReadRecentAsync(
                    directoryPackage,
                    directoryPackage,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            AssertNotStartedHistory(
                sourceUnchangedHistory,
                (directoryNewerLaunch, Now.AddMinutes(-20),
                    Now.AddMinutes(-19)),
                (directoryOlderLaunch, Now.AddMinutes(-30),
                    Now.AddMinutes(-29)));

            Guid foreignPackageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000099");
            Guid foreignLaunchId = Guid.Parse(
                "84000000-0000-4000-8000-000000000599");
            var restoredMutatedStore = new EfSoftwareImportStore(
                targetFactory,
                new Clock());
            _ = await SeedCommittedAsync(
                restoredMutatedStore,
                foreignPackageId,
                withLaunchEntries: true,
                displayName: "Restored-only package",
                sourceKind: SoftwarePackageSourceKind.Directory);
            var restoredCatalog = new EfSoftwareLaunchCatalogReader(
                targetFactory);
            SoftwareLaunchCatalogSnapshot foreignPackage =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await restoredCatalog.ReadAsync(
                        foreignPackageId,
                        foreignPackageId,
                        TestContext.Current.CancellationToken));
            await SeedNotStartedAsync(
                restoredLedger,
                foreignPackage,
                foreignLaunchId,
                Now.AddMinutes(-5),
                Now.AddMinutes(-4));
            SoftwareLaunchHistoryObservation targetOnlyHistory =
                await restoredHistory.ReadRecentAsync(
                    foreignPackageId,
                    foreignPackageId,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            AssertNotStartedHistory(
                targetOnlyHistory,
                (foreignLaunchId, Now.AddMinutes(-5),
                    Now.AddMinutes(-4)));
            SoftwareLaunchHistoryObservation sourceCannotSeeTargetOnly =
                await sourceAfterRestoreHistory.ReadRecentAsync(
                    foreignPackageId,
                    foreignPackageId,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            Assert.Empty(sourceCannotSeeTargetOnly.Entries);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    private static void AssertNotStartedHistory(
        SoftwareLaunchHistoryObservation observation,
        params (Guid LaunchId, DateTimeOffset CreatedAtUtc,
            DateTimeOffset UpdatedAtUtc)[] expected)
    {
        Assert.False(observation.HasMore);
        Assert.Equal(
            expected.Select(item => item.LaunchId),
            observation.Entries.Select(entry => entry.LaunchId));
        Assert.Equal(expected.Length, observation.Entries.Count);
        for (int index = 0; index < expected.Length; index++)
        {
            SoftwareLaunchHistoryEntry entry =
                observation.Entries[index];
            Assert.Equal(
                SoftwareLaunchLedgerState.NotStarted,
                entry.State);
            Assert.Equal(1, entry.Revision);
            Assert.Equal(expected[index].CreatedAtUtc, entry.CreatedAtUtc);
            Assert.Equal(expected[index].UpdatedAtUtc, entry.UpdatedAtUtc);
        }
    }

    private static async Task SeedNotStartedAsync(
        EfSoftwareLaunchLedgerStore ledger,
        SoftwareLaunchCatalogSnapshot package,
        Guid launchId,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc)
    {
        SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(
            package,
            new(
                package.PackageId,
                package.MediaAssetId,
                package.MetadataVersion,
                package.LifecycleVersion,
                LaunchOrdinal: 0));
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await ledger.RecordStartingAsync(
            new(intent, startedAtUtc),
            TestContext.Current.CancellationToken);
        await ledger.AppendTransitionAsync(
            new SoftwareLaunchNotStartedTransition(
                Guid.NewGuid(),
                launchId,
                ExpectedRevision: 0,
                endedAtUtc,
                new SoftwareLaunchNoProcessCreatedEvidence(
                    Guid.NewGuid(),
                    launchId,
                    intent.ConfigFingerprint,
                    SoftwareLaunchNotStartedReason
                        .CancelledBeforeProcessCreation)),
            TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> SeedCommittedAsync(
        EfSoftwareImportStore store,
        Guid packageId,
        bool withLaunchEntries,
        string displayName,
        SoftwarePackageSourceKind sourceKind)
    {
        SoftwareImportIntent intent = Intent(
            Guid.NewGuid(),
            packageId,
            withLaunchEntries,
            displayName,
            sourceKind);
        await store.PrepareImportAsync(
            intent,
            TestContext.Current.CancellationToken);
        SoftwareStagingAssociation association = Association(intent);
        await store.RecordStagingAssociationAsync(
            intent.ImportOperationId,
            association,
            TestContext.Current.CancellationToken);
        SoftwarePublicationTargetBinding target =
            Target(association, intent);
        await store.RecordPublicationTargetAsync(
            intent.ImportOperationId,
            target,
            TestContext.Current.CancellationToken);
        _ = await store.CommitPublishedAsync(
            intent.ImportOperationId,
            Published(target),
            TestContext.Current.CancellationToken);
        return intent.ImportOperationId;
    }

    private static SoftwareImportIntent Intent(
        Guid importId,
        Guid packageId,
        bool withLaunchEntries,
        string displayName,
        SoftwarePackageSourceKind sourceKind)
    {
        SoftwarePackageEntry[] entries =
            sourceKind == SoftwarePackageSourceKind.Directory
                ?
                [
                    new("assets", SoftwareEntryKind.Directory, 0),
                    new(
                        "assets/data.txt",
                        SoftwareEntryKind.File,
                        4,
                        new string('A', 64)),
                    new(
                        "bin/example.exe",
                        SoftwareEntryKind.File,
                        3,
                        new string('B', 64)),
                    new("empty", SoftwareEntryKind.Directory, 0)
                ]
                :
                [
                    new(
                        "assets",
                        SoftwareEntryKind.Directory,
                        0,
                        zipDosLastWrite: 1),
                    new(
                        "assets/data.txt",
                        SoftwareEntryKind.File,
                        4,
                        new string('A', 64),
                        compressedLength: 3,
                        crc32: 1,
                        zipDosLastWrite: 1),
                    new(
                        "bin",
                        SoftwareEntryKind.Directory,
                        0,
                        zipDosLastWrite: 1),
                    new(
                        "bin/example.exe",
                        SoftwareEntryKind.File,
                        3,
                        new string('B', 64),
                        compressedLength: 2,
                        crc32: 2,
                        zipDosLastWrite: 1),
                    new(
                        "empty",
                        SoftwareEntryKind.Directory,
                        0,
                        zipDosLastWrite: 1)
                ];
        var source = new SoftwarePackagePreview(
            sourceKind,
            Path.Combine(
                Path.GetTempPath(),
                sourceKind == SoftwarePackageSourceKind.ZipArchive
                    ? "tracefold-software-source.zip"
                    : "tracefold-software-source"),
            sourceKind == SoftwarePackageSourceKind.ZipArchive
                ? 512
                : null,
            sourceKind == SoftwarePackageSourceKind.ZipArchive
                ? new string('D', 64)
                : null,
            entries,
            totalFileBytes: 7,
            totalCompressedBytes:
                sourceKind == SoftwarePackageSourceKind.ZipArchive
                    ? 5
                    : 0,
            inventorySha256: new string('C', 64));
        var request = new SoftwarePackageImportRequest(
            importId,
            source,
            displayName,
            withLaunchEntries
                ?
                [
                    new SoftwareLaunchEntry(
                        "bin/example.exe",
                        [],
                        "bin")
                ]
                : []);
        return SoftwareImportIntent.Create(request, packageId);
    }

    private static SoftwareStagingAssociation Association(
        SoftwareImportIntent intent)
    {
        Guid operationId = Guid.NewGuid();
        string operationRoot = Path.Combine(
            Path.GetTempPath(),
            "tracefold-stage",
            operationId.ToString("N"));
        var rootIdentity = new RootIdentity(
            0x1234,
            new string('D', 32));
        var ancestor = new RootIdentity(
            0x1234,
            new string('E', 32));
        var payloadIdentity = new RootIdentity(
            0x1234,
            new string('F', 32));
        var root = new RootIdentitySnapshot(
            rootIdentity,
            operationRoot,
            [ancestor],
            ancestryVerified: true);
        return new(
            operationId,
            root,
            payloadIdentity,
            Path.Combine(operationRoot, "payload"),
            intent.Payload.Source,
            intent.Payload);
    }

    private static SoftwarePublicationTargetBinding Target(
        SoftwareStagingAssociation association,
        SoftwareImportIntent intent)
    {
        Guid publicationId = Guid.NewGuid();
        string container =
            ".tracefold-software-publication-"
            + publicationId.ToString("N");
        return new(
            association.OperationId,
            publicationId,
            new RootIdentity(
                0x1234,
                new string('A', 32)),
            association.PayloadIdentity,
            container,
            container + "/payload",
            intent.Payload.PayloadSha256,
            Now);
    }

    private static SoftwarePublishedBinding Published(
        SoftwarePublicationTargetBinding target) =>
        new(
            target,
            target.ExpectedPayloadIdentity,
            target.PlannedPayloadRelativePath,
            target.ObservedAtUtc.AddSeconds(1));

    private static RootClaimRequest Open(SpaceContext context) =>
        new(
            context,
            RootClaimOperation.OpenExistingSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly,
            []);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ContextFactory(string databasePath) :
        IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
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
}
