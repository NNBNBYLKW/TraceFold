using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Diagnostics;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class DataSpacesDesktopServicesTests
{
    [Fact]
    public async Task Launcher_resolves_fresh_ready_context_before_starting_current_executable()
    {
        SpaceId id = SpaceId.Parse(
            "77777777-7777-4777-8777-777777777777");
        SpaceContext context = Context(id, @"C:\Spaces\Work", "Work");
        var opener = new FixedOpener(context);
        var processes = new RecordingProcessStarter();
        string executable = Assembly.GetExecutingAssembly().Location;
        var launcher = new WindowsManagedSpaceLauncher(
            opener,
            processes,
            new FixedExecutablePathProvider(executable));

        ManagedSpaceLaunchRequestResult result =
            await launcher.RequestOpenAsync(id, CancellationToken.None);

        Assert.True(result.Requested);
        Assert.Null(result.ErrorCode);
        Assert.Equal(executable, processes.StartInfo?.FileName);
        Assert.Equal(
            [
                "--managed-space-id",
                id.ToString()
            ],
            processes.StartInfo!.ArgumentList.ToArray());
        Assert.Equal(@"C:\Spaces\Work", opener.ResolvedRoot);
    }

    [Fact]
    public async Task Owned_launcher_uses_scoped_marker_without_production_managed_flag()
    {
        SpaceId id = SpaceId.Parse(
            "77777777-7777-4777-8777-777777777777");
        var opener = new FixedOpener(
            Context(id, @"C:\Spaces\Work", "Work"));
        var processes = new RecordingProcessStarter();
        var markerSource = new RecordingOwnedValidationChildMarkerSource(
            "signed-child-marker");
        var launcher = new WindowsManagedSpaceLauncher(
            opener,
            processes,
            new FixedExecutablePathProvider(
                Assembly.GetExecutingAssembly().Location),
            markerSource);

        ManagedSpaceLaunchRequestResult result =
            await launcher.RequestOpenAsync(id, CancellationToken.None);

        Assert.True(result.Requested);
        Assert.Null(result.ErrorCode);
        Assert.Equal(id, markerSource.TargetSpaceId);
        Assert.Equal(
            [
                "--owned-validation-marker",
                "signed-child-marker"
            ],
            processes.StartInfo!.ArgumentList.ToArray());
        Assert.DoesNotContain(
            "--managed-space-id",
            processes.StartInfo.ArgumentList);
    }

    [Fact]
    public async Task Owned_launcher_returns_child_scope_failure_without_starting()
    {
        SpaceId id = SpaceId.Parse(
            "77777777-7777-4777-8777-777777777777");
        var processes = new RecordingProcessStarter();
        var launcher = new WindowsManagedSpaceLauncher(
            new FixedOpener(
                Context(id, @"C:\Spaces\Work", "Work")),
            processes,
            new FixedExecutablePathProvider(
                Assembly.GetExecutingAssembly().Location),
            new FailingOwnedValidationChildMarkerSource(
                "space.owned_validation_child_scope_mismatch"));

        ManagedSpaceLaunchRequestResult result =
            await launcher.RequestOpenAsync(id, CancellationToken.None);

        Assert.False(result.Requested);
        Assert.Equal(
            "space.owned_validation_child_scope_mismatch",
            result.ErrorCode);
        Assert.Null(processes.StartInfo);
    }

    [Fact]
    public async Task Owned_child_marker_uses_real_ready_target_without_starting_gui()
    {
        string runId = "w1-open-" + Guid.NewGuid().ToString("N");
        string token = Convert.ToBase64String(
                RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        OwnedLegacyTestProvisionResult provision = default!;
        try
        {
            provision = await OwnedLegacyTestProvisioner.PrepareAsync(
                new OwnedLegacyTestProvisionRequest(runId, "initial"),
                token,
                TestContext.Current.CancellationToken);
            using OwnedValidationLaunchEnvironment environment =
                await OwnedValidationSpaceServicesFactory.CreateExplicitAsync(
                    provision.EncodedMarker,
                    token,
                    TestContext.Current.CancellationToken);
            var creator = new ManagedSpaceCreationService(
                environment.Coordinator,
                environment.IdentityProbe);
            ManagedSpaceCreationResult created = await creator.CreateAsync(
                new ManagedSpaceCreationRequest(
                    "Restored target",
                    environment.VerifiedSandboxRoot,
                    "restored",
                    ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
                TestContext.Current.CancellationToken);
            var markerSource =
                new EnvironmentOwnedValidationChildMarkerSource(
                    environment,
                    token);
            var processes = new RecordingProcessStarter();
            var launcher = new WindowsManagedSpaceLauncher(
                environment.Coordinator,
                processes,
                new FixedExecutablePathProvider(
                    Assembly.GetExecutingAssembly().Location),
                markerSource);

            ManagedSpaceLaunchRequestResult result =
                await launcher.RequestOpenAsync(
                    created.SpaceId,
                    TestContext.Current.CancellationToken);

            Assert.True(result.Requested);
            Assert.Null(result.ErrorCode);
            Assert.Equal(
                created.SpaceId,
                markerSource.TargetSpaceId);
            Assert.NotNull(processes.StartInfo);
            string childMarker = Assert.Single(
                processes.StartInfo!.ArgumentList.Skip(1));
            OwnedValidationMarker decoded =
                OwnedValidationMarkerCodec.DecodeAndVerify(
                    childMarker,
                    token);
            Assert.Equal(
                OwnedValidationLaunchMode.Managed,
                decoded.Mode);
            Assert.Equal(created.SpaceId, decoded.ManagedSpaceId);

            using OwnedValidationLaunchEnvironment child =
                await OwnedValidationSpaceServicesFactory.CreateExplicitAsync(
                    childMarker,
                    token,
                    TestContext.Current.CancellationToken);
            Assert.Equal(created.SpaceId, child.ManagedSpaceId);
            Assert.NotNull(child.VerifiedManagedContext);
            Assert.Equal(
                created.SpaceId,
                child.VerifiedManagedContext!.SpaceId);
            await using IRootClaimLease lease =
                await child.Coordinator.AcquireAsync(
                    new RootClaimRequest(
                        child.VerifiedManagedContext,
                        RootClaimOperation.OpenExistingSpace,
                        RootWriterBoundary.CooperatingManagedWritersOnly,
                        []),
                    TestContext.Current.CancellationToken);
            Assert.Equal(created.SpaceId, lease.Context.SpaceId);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(provision.SandboxRootLocator))
            {
                string sandbox = Path.GetFullPath(
                    provision.SandboxRootLocator);
                Assert.Equal(
                    "tracefold-owned-legacy-" + runId,
                    Path.GetFileName(
                        Path.TrimEndingDirectorySeparator(sandbox)));
                if (Directory.Exists(sandbox))
                {
                    Directory.Delete(sandbox, recursive: true);
                }
            }
        }
    }

    [Fact]
    public async Task Launcher_does_not_start_when_fresh_resolution_rejects()
    {
        SpaceId id = SpaceId.Parse(
            "88888888-8888-4888-8888-888888888888");
        var opener = new FixedOpener(
            new ManagedSpaceLaunchPreparationException(
                "space.ready_unavailable"));
        var processes = new RecordingProcessStarter();
        var launcher = new WindowsManagedSpaceLauncher(
            opener,
            processes,
            new FixedExecutablePathProvider(
                Assembly.GetExecutingAssembly().Location));

        ManagedSpaceLaunchRequestResult result =
            await launcher.RequestOpenAsync(id, CancellationToken.None);

        Assert.False(result.Requested);
        Assert.Equal("space.ready_unavailable", result.ErrorCode);
        Assert.Null(processes.StartInfo);
    }

    [Fact]
    public void Restore_staging_is_a_source_root_sibling()
    {
        string root = @"C:\Users\example\AppData\Local\TraceFold";
        string staging = RestoreStagingPathPolicy.For(root);

        Assert.Equal(
            @"C:\Users\example\AppData\Local\TraceFold.RestoreStaging",
            staging);
        Assert.False(staging.StartsWith(
            Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Legacy_protection_context_preserves_explicit_database_path()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-context-" + Guid.NewGuid().ToString("N"));
        string database = Path.Combine(root, "custom", "explicit.db");
        var paths = new AppDataPaths(
            root,
            database,
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));
        var accessor = new DesktopUserDataProtectionContextAccessor(
            paths,
            new RuntimeDiagnosticOptions(
                AppContext.BaseDirectory,
                new RuntimeProductIdentity("1.2.3.4", "1.2.3.4", "1.2.3.4")),
            managedSpace: null);
        string staging = RestoreStagingPathPolicy.For(root);
        try
        {
            UserDataProtectionSourceContext context =
                accessor.GetRequiredContext();

            Assert.Equal(root, context.SourceDataRoot);
            Assert.Equal(database, context.SourceDatabasePath);
            Assert.Equal(
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                context.SourceSpaceState);
            Assert.Null(context.SourceSpaceId);
            Assert.False(Directory.Exists(staging));
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    [Fact]
    public void Managed_protection_context_does_not_acquire_or_create_staging()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-managed-context-" + Guid.NewGuid().ToString("N"));
        SpaceContext managed = Context(
            SpaceId.Parse(
                "99999999-9999-4999-8999-999999999999"),
            root,
            "Managed");
        var accessor = new DesktopUserDataProtectionContextAccessor(
            new AppDataPaths(
                root,
                Path.Combine(
                    root,
                    SpaceDescriptorContract.DatabaseRelativePath),
                Path.Combine(root, SpaceDescriptorContract.LogsDirectory),
                Path.Combine(root, SpaceDescriptorContract.WorkDirectory)),
            new RuntimeDiagnosticOptions(
                AppContext.BaseDirectory,
                new RuntimeProductIdentity("1.2.3.4", "1.2.3.4", "1.2.3.4")),
            managed);
        string staging = RestoreStagingPathPolicy.For(root);

        UserDataProtectionSourceContext context =
            accessor.GetRequiredContext();

        Assert.Equal(managed.SpaceId.ToString(), context.SourceSpaceId);
        Assert.False(Directory.Exists(root));
        Assert.False(Directory.Exists(staging));
    }

    private static SpaceContext Context(
        SpaceId id,
        string root,
        string displayName) =>
        new(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                root,
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));

    private sealed class FixedOpener : IManagedSpaceOpener
    {
        private readonly SpaceContext? _context;
        private readonly Exception? _error;

        public FixedOpener(SpaceContext context) => _context = context;

        public FixedOpener(Exception error) => _error = error;

        public string? ResolvedRoot { get; private set; }

        public ValueTask<SpaceContext> ResolveRegisteredReadyAsync(
            SpaceId spaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_error is not null)
            {
                throw _error;
            }

            ResolvedRoot = _context!.DataRoot.CanonicalPath;
            return ValueTask.FromResult(_context);
        }
    }

    private sealed class RecordingProcessStarter : IProcessStarter
    {
        public ProcessStartInfo? StartInfo { get; private set; }

        public void Start(ProcessStartInfo startInfo) => StartInfo = startInfo;
    }

    private sealed class RecordingOwnedValidationChildMarkerSource(string marker)
        : IOwnedValidationChildMarkerSource
    {
        public SpaceId? TargetSpaceId { get; private set; }

        public ValueTask<string> CreateManagedChildMarkerAsync(
            SpaceId targetSpaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TargetSpaceId = targetSpaceId;
            return ValueTask.FromResult(marker);
        }
    }

    private sealed class FailingOwnedValidationChildMarkerSource(string code)
        : IOwnedValidationChildMarkerSource
    {
        public ValueTask<string> CreateManagedChildMarkerAsync(
            SpaceId targetSpaceId,
            CancellationToken cancellationToken)
        {
            _ = targetSpaceId;
            _ = cancellationToken;
            throw new SpaceClaimException(code);
        }
    }

    private sealed class EnvironmentOwnedValidationChildMarkerSource(
        OwnedValidationLaunchEnvironment environment,
        string token) : IOwnedValidationChildMarkerSource
    {
        public SpaceId? TargetSpaceId { get; private set; }

        public ValueTask<string> CreateManagedChildMarkerAsync(
            SpaceId targetSpaceId,
            CancellationToken cancellationToken)
        {
            TargetSpaceId = targetSpaceId;
            return environment.CreateManagedChildMarkerAsync(
                targetSpaceId,
                token,
                cancellationToken);
        }
    }

    private sealed class FixedExecutablePathProvider(string path)
        : IManagedSpaceExecutablePathProvider
    {
        public string? GetCurrentExecutablePath() => path;
    }
}
