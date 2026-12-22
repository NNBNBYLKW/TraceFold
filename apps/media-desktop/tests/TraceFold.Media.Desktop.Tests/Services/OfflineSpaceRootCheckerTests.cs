using System.Security.Principal;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class OfflineSpaceRootCheckerTests
{
    [Fact]
    public async Task Whole_space_root_matches_drive_alias_without_writes()
    {
        using OfflineFixture fixture = OfflineFixture.Create();
        Dictionary<string, (long Bytes, string Sha256)> before =
            fixture.SnapshotFiles();

        OfflineSpaceRootCheckResult byDrive =
            await fixture.Coordinator.CheckOfflineRootAsync(
                fixture.SpaceId,
                fixture.RootPath,
                TestContext.Current.CancellationToken);
        OfflineSpaceRootCheckResult byVolumePath =
            await fixture.Coordinator.CheckOfflineRootAsync(
                fixture.SpaceId,
                fixture.Registration.CanonicalPath,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            OfflineSpaceRootCheckState.Matched,
            byDrive.State);
        Assert.True(byDrive.PhysicalIdentityMatches == true);
        Assert.True(byDrive.DescriptorMatches == true);
        Assert.Equal(
            fixture.Registration.CanonicalPath,
            byDrive.ObservedCanonicalRoot);
        Assert.Equal(
            OfflineSpaceRootCheckState.Matched,
            byVolumePath.State);
        Assert.Equal(before, fixture.SnapshotFiles());
    }

    [Fact]
    public async Task Same_descriptor_on_different_physical_root_is_mismatch()
    {
        using OfflineFixture fixture = OfflineFixture.Create();
        string copy = fixture.CreateDescriptorCopy();

        OfflineSpaceRootCheckResult result =
            await fixture.Coordinator.CheckOfflineRootAsync(
                fixture.SpaceId,
                copy,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            OfflineSpaceRootCheckState.Mismatch,
            result.State);
        Assert.True(result.PhysicalIdentityMatches == false);
        Assert.Null(result.DescriptorMatches);
        Assert.Equal(
            "space.offline_root.physical_identity_mismatch",
            result.ReasonCode);
    }

    [Fact]
    public async Task Stable_different_descriptor_is_mismatch()
    {
        using OfflineFixture fixture = OfflineFixture.Create();
        fixture.ReplaceDescriptor(
            new SpaceDescriptor(
                fixture.SpaceId,
                "Different descriptor bytes"));

        OfflineSpaceRootCheckResult result =
            await fixture.Coordinator.CheckOfflineRootAsync(
                fixture.SpaceId,
                fixture.RootPath,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            OfflineSpaceRootCheckState.Mismatch,
            result.State);
        Assert.True(result.PhysicalIdentityMatches == true);
        Assert.True(result.DescriptorMatches == false);
        Assert.Equal(
            "space.offline_root.descriptor_mismatch",
            result.ReasonCode);
    }

    [Fact]
    public async Task Locked_descriptor_is_unknown_not_mismatch()
    {
        using OfflineFixture fixture = OfflineFixture.Create();
        await using var locked = new FileStream(
            fixture.DescriptorPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);

        OfflineSpaceRootCheckResult result =
            await fixture.Coordinator.CheckOfflineRootAsync(
                fixture.SpaceId,
                fixture.RootPath,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            OfflineSpaceRootCheckState.Unknown,
            result.State);
        Assert.True(result.PhysicalIdentityMatches == true);
        Assert.Null(result.DescriptorMatches);
        Assert.Equal(
            "space.offline_root.descriptor_unavailable_or_unknown",
            result.ReasonCode);
    }

    [Fact]
    public async Task Missing_candidate_root_is_unknown()
    {
        using OfflineFixture fixture = OfflineFixture.Create();
        string missing = Path.Combine(
            fixture.WorkspacePath,
            "missing-root");

        OfflineSpaceRootCheckResult result =
            await fixture.Coordinator.CheckOfflineRootAsync(
                fixture.SpaceId,
                missing,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            OfflineSpaceRootCheckState.Unknown,
            result.State);
        Assert.Null(result.PhysicalIdentityMatches);
        Assert.Null(result.DescriptorMatches);
    }

    [Fact]
    public async Task Catalog_change_before_final_publish_is_unknown()
    {
        using OfflineFixture fixture = OfflineFixture.Create();
        var gate = new CandidateResolveGate(
            fixture.RootPath,
            blockOnCall: 2);
        JsonRootClaimCoordinator coordinator =
            fixture.CreateCoordinator(gate);

        Task<OfflineSpaceRootCheckResult> pending = Task.Run(
            async () => await coordinator.CheckOfflineRootAsync(
                fixture.SpaceId,
                fixture.RootPath,
                TestContext.Current.CancellationToken));
        await gate.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        fixture.WriteRegistry(generation: 2);
        gate.Release.TrySetResult();
        OfflineSpaceRootCheckResult result = await pending.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            OfflineSpaceRootCheckState.Unknown,
            result.State);
        Assert.Equal(
            "space.offline_root.catalog_changed",
            result.ReasonCode);
    }

    private sealed class OfflineFixture : IDisposable
    {
        private OfflineFixture(
            string workspacePath,
            string rootPath,
            string namespacePath,
            string descriptorPath,
            string registryPath,
            string userScope,
            SpaceId spaceId,
            SpaceRootRegistration registration,
            JsonRootClaimCoordinator coordinator)
        {
            WorkspacePath = workspacePath;
            RootPath = rootPath;
            NamespacePath = namespacePath;
            DescriptorPath = descriptorPath;
            RegistryPath = registryPath;
            UserScope = userScope;
            SpaceId = spaceId;
            Registration = registration;
            Coordinator = coordinator;
        }

        public string WorkspacePath { get; }
        public string RootPath { get; }
        public string NamespacePath { get; }
        public string DescriptorPath { get; }
        public string RegistryPath { get; }
        public string UserScope { get; }
        public SpaceId SpaceId { get; }
        public SpaceRootRegistration Registration { get; }
        public JsonRootClaimCoordinator Coordinator { get; }

        public static OfflineFixture Create()
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException(
                    "space.windows_identity_required");
            }

            DirectoryInfo temp = Directory.CreateTempSubdirectory(
                "tracefold-offline-root-");
            string workspace = Path.Combine(
                temp.FullName,
                "fixture");
            string root = Path.Combine(workspace, "space-a");
            string namespacePath = Path.Combine(
                workspace,
                "namespace");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(namespacePath);

            var spaceId = new SpaceId(Guid.NewGuid());
            byte[] descriptorBytes = SpaceDescriptorCodec.Serialize(
                new SpaceDescriptor(spaceId, "Offline whole space"));
            string descriptorPath = Path.Combine(
                root,
                SpaceDescriptorContract.RelativeFileName);
            File.WriteAllBytes(descriptorPath, descriptorBytes);
            string descriptorSha256 =
                SpaceDescriptorCodec.ComputeRawSha256(descriptorBytes);
            RootIdentitySnapshot snapshot;
            var resolver = new Win32RootIdentityResolver();
            using (IRootIdentityHandle handle = resolver.Resolve(root))
            {
                snapshot = handle.Snapshot;
            }
            var registration = new SpaceRootRegistration(
                spaceId,
                snapshot.CanonicalPath,
                snapshot.Identity,
                descriptorSha256);
            string userScope =
                WindowsIdentity.GetCurrent().User?.Value
                ?? throw new InvalidOperationException("user_scope");
            string registryPath = Path.Combine(
                namespacePath,
                "spaces-registry.json");
            File.WriteAllBytes(
                Path.Combine(
                    namespacePath,
                    "spaces-registry.lock"),
                []);
            WriteRegistryFile(
                registryPath,
                userScope,
                registration,
                generation: 1);
            var location = new SpaceRegistryLocation(
                namespacePath,
                userScope);
            var coordinator = new JsonRootClaimCoordinator(
                location,
                new Win32RootIdentityResolver(),
                Guid.NewGuid());
            return new(
                workspace,
                root,
                namespacePath,
                descriptorPath,
                registryPath,
                userScope,
                spaceId,
                registration,
                coordinator);
        }

        public JsonRootClaimCoordinator CreateCoordinator(
            ISpaceRootIdentityResolver resolver) =>
            new(
                new SpaceRegistryLocation(NamespacePath, UserScope),
                resolver,
                Guid.NewGuid());

        public string CreateDescriptorCopy()
        {
            string copyRoot = Path.Combine(
                WorkspacePath,
                "copied-root");
            Directory.CreateDirectory(copyRoot);
            File.Copy(
                DescriptorPath,
                Path.Combine(
                    copyRoot,
                    SpaceDescriptorContract.RelativeFileName));
            return copyRoot;
        }

        public void ReplaceDescriptor(SpaceDescriptor descriptor) =>
            File.WriteAllBytes(
                DescriptorPath,
                SpaceDescriptorCodec.Serialize(descriptor));

        public void WriteRegistry(long generation) =>
            WriteRegistryFile(
                RegistryPath,
                UserScope,
                Registration,
                generation);

        public Dictionary<string, (long Bytes, string Sha256)>
            SnapshotFiles()
        {
            var result = new Dictionary<string, (long, string)>(
                StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(
                WorkspacePath,
                "*",
                SearchOption.AllDirectories))
            {
                result[Path.GetRelativePath(WorkspacePath, file)] =
                    (new FileInfo(file).Length, Sha256File(file));
            }
            return result;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(
                    Path.GetDirectoryName(WorkspacePath)!,
                    recursive: true);
            }
            catch
            {
            }
        }

        private static void WriteRegistryFile(
            string path,
            string userScope,
            SpaceRootRegistration registration,
            long generation)
        {
            var document = new SpaceRegistryDocument(
                userScope,
                generation,
                WriterCatalogState.Initialized,
                [registration],
                []);
            File.WriteAllBytes(
                path,
                SpaceRegistryCodec.Serialize(document));
        }

        private static string Sha256File(string path) =>
            Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    File.ReadAllBytes(path)));
    }

    private sealed class CandidateResolveGate(
        string candidateRoot,
        int blockOnCall) : ISpaceRootIdentityResolver
    {
        private readonly Win32RootIdentityResolver _inner = new();
        private int _candidateCalls;

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IRootIdentityHandle Resolve(string directoryPath)
        {
            IRootIdentityHandle handle =
                _inner.Resolve(directoryPath);
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    directoryPath,
                    candidateRoot))
            {
                return handle;
            }
            int call = Interlocked.Increment(ref _candidateCalls);
            if (call == blockOnCall)
            {
                Entered.TrySetResult();
                try
                {
                    Release.Task.GetAwaiter().GetResult();
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
            return handle;
        }
    }
}
