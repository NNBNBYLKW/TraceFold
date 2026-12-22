using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Composition;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

[Trait("Effects", "OwnedNativeFilesystemSqlite")]
public sealed class DataProtectionSelectedOriginalsPersistenceTests
{
    [Fact]
    public async Task Managed_host_searches_across_queries_and_backs_up_exact_files()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-selected-originals-");
        try
        {
            string root = fixture.FullName;
            string spacesParent = Path.Combine(root, "spaces");
            string registryDirectory = Path.Combine(root, "registry");
            string backupParent = Path.Combine(root, "backups");
            Directory.CreateDirectory(spacesParent);
            Directory.CreateDirectory(backupParent);

            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userScope = identity.User?.Value
                ?? throw new InvalidOperationException(
                    "The test Windows identity has no user SID.");
            var resolver = new Win32RootIdentityResolver();
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(registryDirectory, userScope),
                resolver,
                Guid.NewGuid());
            ManagedSpaceCreationResult created =
                await new ManagedSpaceCreationService(
                    coordinator,
                    resolver).CreateAsync(
                    new ManagedSpaceCreationRequest(
                        "Selected originals source",
                        spacesParent,
                        "source",
                        ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
                    TestContext.Current.CancellationToken);
            Assert.True(created.Ready);
            SpaceContext context =
                await coordinator.ResolveRegisteredReadyAsync(
                    created.SpaceId,
                    TestContext.Current.CancellationToken);
            await using IRootClaimLease lease =
                await coordinator.AcquireAsync(
                    new RootClaimRequest(
                        context,
                        RootClaimOperation.OpenExistingSpace,
                        RootWriterBoundary.CooperatingManagedWritersOnly,
                        []),
                    TestContext.Current.CancellationToken);
            var preferences = new UiPreferencesRuntime(
                new SessionUiPreferencesStore(created.Paths));

            using IHost host = DesktopCompositionRoot.BuildManagedHost(
                created.Paths,
                lease,
                coordinator,
                preferences);
            IDbContextFactory<MediaDesktopDbContext> contextFactory =
                host.Services.GetRequiredService<
                    IDbContextFactory<MediaDesktopDbContext>>();
            string libraryRoot = Path.Combine(
                context.DataRoot.CanonicalPath,
                SpaceDescriptorContract.LibraryDirectory);
            string inboxRoot = Path.Combine(
                context.DataRoot.CanonicalPath,
                SpaceDescriptorContract.InboxDirectory);
            string workRoot = Path.Combine(
                context.DataRoot.CanonicalPath,
                SpaceDescriptorContract.WorkDirectory);
            Directory.CreateDirectory(libraryRoot);
            Directory.CreateDirectory(inboxRoot);
            Directory.CreateDirectory(workRoot);
            IDirectorySettingsStore settings =
                host.Services.GetRequiredService<IDirectorySettingsStore>();
            await settings.SaveAsync(
                new LibraryFolders(inboxRoot, libraryRoot, workRoot),
                TestContext.Current.CancellationToken);
            LibraryFolders? storedSettings = await settings.LoadAsync(
                TestContext.Current.CancellationToken);
            Assert.NotNull(storedSettings);
            Assert.Equal(libraryRoot, storedSettings!.LibraryDirectory);
            byte[] firstBytes =
                [0x46, 0x69, 0x72, 0x73, 0x74, 0x2D, 0x41];
            byte[] secondBytes =
                [0x53, 0x65, 0x63, 0x6F, 0x6E, 0x64, 0x2D, 0x42];
            Guid firstId = Guid.Parse(
                "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
            Guid secondId = Guid.Parse(
                "BBBBBBBB-BBBB-4BBB-8BBB-BBBBBBBBBBBB");
            string firstRelativePath = "first-alpha.jpg";
            string secondRelativePath = "second-beta.jpg";
            await SeedFormalAssetAsync(
                contextFactory,
                libraryRoot,
                firstId,
                firstRelativePath,
                "Same display name",
                firstRelativePath,
                firstBytes);
            await SeedFormalAssetAsync(
                contextFactory,
                libraryRoot,
                secondId,
                secondRelativePath,
                "Same display name",
                secondRelativePath,
                secondBytes);
            Assert.True(File.Exists(Path.Combine(
                libraryRoot,
                firstRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar))));

            DataProtectionViewModel viewModel =
                host.Services.GetRequiredService<DataProtectionViewModel>();
            viewModel.SelectedBackupIntent =
                viewModel.BackupIntentOptions.Single(option =>
                    option.Value
                        == UserDataBackupIntent.SelectedOriginals);
            viewModel.BackupDestinationParentDirectory = backupParent;

            viewModel.BackupSearchText = "first-alpha";
            await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(
                null);
            BackupOriginalCandidateViewModel firstRow =
                Assert.Single(viewModel.BackupOriginalCandidates);
            Assert.Equal(firstId, firstRow.AssetId);
            firstRow.IsSelected = true;

            viewModel.BackupSearchText = "second-beta";
            await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(
                null);
            BackupOriginalCandidateViewModel secondRow =
                Assert.Single(viewModel.BackupOriginalCandidates);
            Assert.Equal(secondId, secondRow.AssetId);
            secondRow.IsSelected = true;
            Assert.Equal(2, viewModel.SelectedOriginalCount);

            viewModel.BackupDirectoryName = "both-selected";
            await viewModel.CreateBackupCommand.ExecuteAsync(null);
            string bothManifestPath = Assert.Single(
                Directory.GetFiles(
                    backupParent,
                    "manifest.json",
                    SearchOption.AllDirectories),
                path => Path.GetFileName(
                    Path.GetDirectoryName(path)) == "both-selected");
            Assert.True(
                File.Exists(bothManifestPath),
                viewModel.BackupStatusMessage);
            string bothBackupRoot =
                Path.GetDirectoryName(bothManifestPath)!;
            UserDataBackupManifest bothManifest =
                UserDataBackupManifestJson.Deserialize(
                    await File.ReadAllBytesAsync(
                        bothManifestPath,
                        TestContext.Current.CancellationToken));
            Assert.True(bothManifest.OriginalsIncluded);
            Assert.True(
                bothManifest.Completeness
                    == UserDataBackupCompleteness.CompleteWithOriginals
                || bothManifest.Completeness
                    == UserDataBackupCompleteness.PartialWithOriginals,
                bothManifest.Completeness);
            await CaptureManifestSummaryAsync(bothManifest);
            Assert.Empty(bothManifest.OriginalIssues ?? []);
            Assert.Equal(2, bothManifest.Originals.Length);
            AssertOriginal(
                bothManifest,
                bothBackupRoot,
                firstRelativePath,
                firstBytes);
            AssertOriginal(
                bothManifest,
                bothBackupRoot,
                secondRelativePath,
                secondBytes);

            viewModel.SelectedBackupOriginals.Single(
                row => row.AssetId == firstId)
                .RemoveCommand.Execute(null);
            Assert.Equal(1, viewModel.SelectedOriginalCount);
            viewModel.BackupDirectoryName = "second-only";
            await viewModel.CreateBackupCommand.ExecuteAsync(null);
            string secondManifestPath = Assert.Single(
                Directory.GetFiles(
                    backupParent,
                    "manifest.json",
                    SearchOption.AllDirectories),
                path => Path.GetFileName(
                    Path.GetDirectoryName(path)) == "second-only");
            UserDataBackupManifest secondManifest =
                UserDataBackupManifestJson.Deserialize(
                    await File.ReadAllBytesAsync(
                        secondManifestPath,
                        TestContext.Current.CancellationToken));
            Assert.Empty(secondManifest.OriginalIssues ?? []);
            UserDataBackupOriginalMember only =
                Assert.Single(secondManifest.Originals);
            Assert.Equal(
                UserDataBackupOriginalSelectionPolicy.NormalizeRelativePath(
                    secondRelativePath),
                only.RelativePath);
            AssertOriginal(
                secondManifest,
                Path.GetDirectoryName(secondManifestPath)!,
                secondRelativePath,
                secondBytes);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
            {
                Directory.Delete(fixture.FullName, recursive: true);
            }
        }
    }

    private static async Task SeedFormalAssetAsync(
        IDbContextFactory<MediaDesktopDbContext> contextFactory,
        string libraryRoot,
        Guid assetId,
        string actualFilename,
        string displayName,
        string relativePath,
        byte[] bytes)
    {
        string sourcePath = Path.Combine(
            libraryRoot,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        string? sourceDirectory = Path.GetDirectoryName(sourcePath);
        Assert.NotNull(sourceDirectory);
        Directory.CreateDirectory(sourceDirectory);
        await File.WriteAllBytesAsync(
            sourcePath,
            bytes,
            TestContext.Current.CancellationToken);
        DateTimeOffset now =
            new(2026, 12, 5, 7, 0, 0, TimeSpan.Zero);
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(
                TestContext.Current.CancellationToken);
        context.MediaAssets.Add(new MediaAssetRow
        {
            Id = assetId,
            MediaKind = MediaKind.Image,
            ActualFilename = actualFilename,
            RelativePath = relativePath,
            NormalizedRelativePath = relativePath.ToUpperInvariant(),
            DisplayName = displayName,
            Size = bytes.LongLength,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Active,
            LifecycleVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        await context.SaveChangesAsync(
            TestContext.Current.CancellationToken);
    }

    private static void AssertOriginal(
        UserDataBackupManifest manifest,
        string backupRoot,
        string relativePath,
        byte[] expectedBytes)
    {
        string normalizedRelativePath =
            UserDataBackupOriginalSelectionPolicy.NormalizeRelativePath(
                relativePath);
        UserDataBackupOriginalMember member =
            Assert.Single(
                manifest.Originals,
                item => item.RelativePath == normalizedRelativePath);
        string expectedSha256 =
            Convert.ToHexString(SHA256.HashData(expectedBytes));
        Assert.Equal(expectedBytes.LongLength, member.ByteLength);
        Assert.Equal(expectedSha256, member.Sha256);

        string storedRelativePath =
            UserDataBackupOriginalSelectionPolicy.BuildStoredRelativePath(
                member.RootKey,
                member.RelativePath);
        string storedPath = Path.Combine(
            backupRoot,
            storedRelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar));
        Assert.True(File.Exists(storedPath));
        Assert.Equal(expectedBytes, File.ReadAllBytes(storedPath));
    }

    private static async Task CaptureManifestSummaryAsync(
        UserDataBackupManifest manifest)
    {
        string? outputPath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D1_MANIFEST_CAPTURE");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        string fullPath = Path.GetFullPath(outputPath);
        string? outputDirectory = Path.GetDirectoryName(fullPath);
        Assert.NotNull(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var summary = new
        {
            manifest.Completeness,
            manifest.UiPreferences?.State,
            LibraryRoot = manifest.RootMappings.SingleOrDefault(
                root => root.RootKey
                    == UserDataBackupOriginalRootKey.Library),
            OriginalIssues = manifest.OriginalIssues ?? [],
            Originals = manifest.Originals.Select(original => new
            {
                original.RootKey,
                original.RelativePath,
                original.ByteLength,
                original.Sha256
            })
        };
        await using FileStream stream = new(
            fullPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        await JsonSerializer.SerializeAsync(
            stream,
            summary,
            new JsonSerializerOptions { WriteIndented = true },
            TestContext.Current.CancellationToken);
    }
}
