using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.LibraryLifecycle;

public sealed class LibraryLifecycleBackupRestoreTests
{
    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Lifecycle_history_survives_backup_new_space_restore_and_reopen()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string fixtureRoot = Directory
            .CreateTempSubdirectory("tracefold-d3-restore-")
            .FullName;
        try
        {
            var resolver = new Win32RootIdentityResolver();
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            string sid = user.User?.Value
                ?? throw new InvalidOperationException(
                    "d3-restore.windows_user_scope_required");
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
                        "D3 source",
                        spacesParent,
                        "source",
                        ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
                    token);
            Assert.True(source.Ready);
            SpaceContext sourceContext =
                await coordinator.ResolveRegisteredReadyAsync(
                    source.SpaceId,
                    token);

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

            Guid firstAssetId = Guid.Parse(
                "31111111-2222-4333-8444-555555555555");
            Guid secondAssetId = Guid.Parse(
                "32222222-3333-4444-8555-666666666666");
            byte[] firstBytes = [1, 4, 7, 10, 13, 16, 19];
            byte[] secondBytes = [2, 5, 8, 11, 14, 17, 20, 23];
            string firstSha = Convert.ToHexString(
                SHA256.HashData(firstBytes));
            string secondSha = Convert.ToHexString(
                SHA256.HashData(secondBytes));
            string firstFilename = "first.png";
            string secondFilename = "second.png";
            string firstPath =
                Path.Combine(sourceLibrary, firstFilename);
            string secondPath =
                Path.Combine(sourceLibrary, secondFilename);
            await File.WriteAllBytesAsync(firstPath, firstBytes, token);
            await File.WriteAllBytesAsync(secondPath, secondBytes, token);

            Guid firstOperationId = Guid.Parse(
                "33333333-4444-4555-8666-777777777777");
            Guid secondOperationId = Guid.Parse(
                "34444444-5555-4666-8777-888888888888");
            DateTimeOffset firstRecorded =
                DateTimeOffset.Parse("2026-12-05T10:00:00Z");
            DateTimeOffset secondRecorded =
                DateTimeOffset.Parse("2026-12-05T10:05:00Z");
            LibraryLifecycleHostScope sourceScope;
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

                var contentUses =
                    new LibraryLifecycleContentUseRegistry();
                var settings = new EfDirectorySettingsStore(contexts);
                await using var grants =
                    new CurrentHostLibraryLifecycleGrantFactory(
                        contexts,
                        source.Paths,
                        settings,
                        coordinator,
                        contentUses,
                        managedLease: sourceLease);
                var store = new EfLibraryLifecycleStore(
                    grants,
                    contexts,
                    new DirectoryComicSourceReader(),
                    new UnusedSoftwareLaunchGate());
                var service = new LibraryLifecycleService(store);
                sourceScope = await service.GetScopeAsync(token);
                Assert.Equal(
                    source.SpaceId,
                    sourceScope.SpaceId);

                await using (MediaDesktopDbContext database =
                    await contexts.CreateDbContextAsync(token))
                {
                    database.MediaAssets.AddRange(
                        ImageAsset(
                            firstAssetId,
                            firstFilename,
                            firstBytes.Length,
                            firstSha,
                            sourceScope,
                            firstRecorded),
                        ImageAsset(
                            secondAssetId,
                            secondFilename,
                            secondBytes.Length,
                            secondSha,
                            sourceScope,
                            secondRecorded));
                    database.LibraryLifecycleOperations.AddRange(
                        EncodedOperation(
                            sourceScope,
                            firstAssetId,
                            firstFilename,
                            firstSha,
                            firstBytes.Length,
                            firstOperationId,
                            firstRecorded),
                        EncodedOperation(
                            sourceScope,
                            secondAssetId,
                            secondFilename,
                            secondSha,
                            secondBytes.Length,
                            secondOperationId,
                            secondRecorded));
                    await database.SaveChangesAsync(token);
                }

                LibraryLifecycleHistoryPage sourceFirst =
                    await service.GetHistoryAsync(
                        firstAssetId,
                        limit: 20,
                        token);
                Assert.Single(sourceFirst.Entries);
                Assert.Equal(
                    firstOperationId,
                    sourceFirst.Entries[0].OperationId);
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
                        "d3-history",
                        UserDataBackupSourceSpaceState.Assigned,
                        source.SpaceId.Value.ToString("D"),
                        "desktop-tests",
                        Array.Empty<UserDataBackupRootReference>(),
                        IncludeOriginals: true,
                        OriginalSelections:
                        [
                            Selection(
                                firstFilename,
                                firstBytes,
                                firstSha),
                            Selection(
                                secondFilename,
                                secondBytes,
                                secondSha)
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
                    "d3-history"),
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
                            "D3 target"),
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
            Assert.Equal(
                firstBytes,
                await File.ReadAllBytesAsync(
                    Path.Combine(targetLibrary, firstFilename),
                    token));
            Assert.Equal(
                secondBytes,
                await File.ReadAllBytesAsync(
                    Path.Combine(targetLibrary, secondFilename),
                    token));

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
            var targetSettings = new EfDirectorySettingsStore(targetContexts);
            var targetContentUses =
                new LibraryLifecycleContentUseRegistry();
            await using var targetGrants =
                new CurrentHostLibraryLifecycleGrantFactory(
                    targetContexts,
                    targetPaths,
                    targetSettings,
                    reopenedCoordinator,
                    targetContentUses,
                    managedLease: targetLease);
            var targetStore = new EfLibraryLifecycleStore(
                targetGrants,
                targetContexts,
                new DirectoryComicSourceReader(),
                new UnusedSoftwareLaunchGate());
            var targetService = new LibraryLifecycleService(targetStore);
            LibraryLifecycleHostScope targetScopeValue =
                await targetService.GetScopeAsync(token);
            Assert.Equal(
                applied.SpaceId,
                targetScopeValue.SpaceId);
            Assert.NotEqual(
                sourceScope.SpaceId,
                targetScopeValue.SpaceId);

            LibraryLifecycleHistoryPage targetFirst =
                await targetService.GetHistoryAsync(
                    firstAssetId,
                    limit: 20,
                    token);
            LibraryLifecycleHistoryPage targetSecond =
                await targetService.GetHistoryAsync(
                    secondAssetId,
                    limit: 20,
                    token);
            Assert.Single(targetFirst.Entries);
            Assert.Single(targetSecond.Entries);
            Assert.Equal(
                firstOperationId,
                targetFirst.Entries[0].OperationId);
            Assert.Equal(
                secondOperationId,
                targetSecond.Entries[0].OperationId);
            Assert.Equal(
                LibraryLifecycleAction.Archive,
                targetFirst.Entries[0].Action);
            Assert.Equal(
                LibraryLifecycleState.Active,
                targetFirst.Entries[0].FromState);
            Assert.Equal(
                LibraryLifecycleState.Archived,
                targetFirst.Entries[0].TargetState);
            Assert.Equal(
                firstRecorded,
                targetFirst.Entries[0].RecordedAtUtc);
            Assert.Equal(
                secondRecorded,
                targetSecond.Entries[0].RecordedAtUtc);
            Assert.Empty(
                (await targetService.GetHistoryAsync(
                    Guid.Parse(
                        "35555555-6666-4777-8888-999999999999"),
                    limit: 20,
                    token)).Entries);

            await using (MediaDesktopDbContext targetDatabase =
                await targetContexts.CreateDbContextAsync(token))
            {
                MediaAssetRow targetFirstRow =
                    await targetDatabase.MediaAssets.SingleAsync(
                        row => row.Id == firstAssetId,
                        token);
                targetFirstRow.DisplayName = "target-only change";
                await targetDatabase.SaveChangesAsync(token);
            }
            Assert.Equal(
                sourceBefore,
                await File.ReadAllBytesAsync(
                    source.Paths.DatabasePath,
                    token));
        }
        finally
        {
            if (Directory.Exists(fixtureRoot))
            {
                Directory.Delete(fixtureRoot, recursive: true);
            }
        }
    }

    private static MediaAssetRow ImageAsset(
        Guid assetId,
        string filename,
        long length,
        string sha256,
        LibraryLifecycleHostScope scope,
        DateTimeOffset time)
    {
        _ = scope;
        return new MediaAssetRow
        {
            Id = assetId,
            MediaKind = MediaKind.Image,
            ActualFilename = filename,
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            StorageRoot = LibraryStorageRoot.Library,
            DisplayName = "Same history title",
            Size = length,
            Sha256 = sha256,
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Archived,
            LifecycleVersion = 2,
            CreatedAtUtc = time,
            UpdatedAtUtc = time
        };
    }

    private static LibraryLifecycleOperationRow EncodedOperation(
        LibraryLifecycleHostScope scope,
        Guid assetId,
        string filename,
        string sha256,
        long length,
        Guid operationId,
        DateTimeOffset recordedAtUtc)
    {
        var request = new LibraryLifecycleRequest(
            scope,
            operationId,
            assetId,
            LibraryLifecycleAction.Archive,
            ExpectedMetadataVersion: 1,
            ExpectedLifecycleVersion: 1);
        var binding = new LibraryLifecycleBinding(
            scope,
            assetId,
            MetadataVersion: 1,
            LifecycleVersion: 1,
            new LibraryLifecycleContentIdentity(
                MediaKind.Image,
                LibraryAssetEntryKind.File,
                sha256,
                length),
            filename.ToUpperInvariant());
        var preview = new LibraryLifecyclePreview(
            request,
            binding,
            LibraryLifecycleState.Active,
            LibraryLifecycleState.Archived);
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(
                preview,
                binding with { LifecycleVersion = 2 });
        return new LibraryLifecycleOperationRow
        {
            OperationId = operationId,
            AssetId = assetId,
            PayloadVersion = LibraryLifecycleOperationCodec
                .CurrentPayloadVersion,
            IntentJson = encoded.IntentJson,
            ResultJson = encoded.ResultJson,
            RecordedAtUtc = recordedAtUtc
        };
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

    private static RootClaimRequest Open(SpaceContext context) =>
        new(
            context,
            RootClaimOperation.OpenExistingSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly,
            []);

    private sealed class ContextFactory(
        string databasePath) :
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

    private sealed class UnusedSoftwareLaunchGate
        : ISoftwareLaunchAdmissionGate
    {
        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ISoftwareLaunchAdmissionLease BeginAttempt(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ISoftwareLaunchMaintenanceLease>
            SealForMaintenanceAsync(
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SoftwareLaunchAdmissionSealObservation>
            SealForShutdownAsync(
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
