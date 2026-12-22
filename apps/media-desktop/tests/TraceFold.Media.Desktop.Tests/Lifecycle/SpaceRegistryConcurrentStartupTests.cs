using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class SpaceRegistryConcurrentStartupTests
{
    [Fact]
    public async Task Recovery_discovery_waits_for_a_transient_control_lock_in_another_process()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.windows_required");
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string workspace = WorkspaceRoot();
        string root = Path.Combine(
            workspace,
            ".cache",
            "tmp",
            "w1-registry-lock-" + Guid.NewGuid().ToString("N"));
        string namespaceDirectory = Path.Combine(root, "namespace");
        Directory.CreateDirectory(namespaceDirectory);

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string userScope = identity.User?.Value
            ?? throw new InvalidOperationException("test.user_scope_required");
        string lockPath = Path.Combine(
            namespaceDirectory,
            SpaceRegistryFile.LockFileName);
        File.WriteAllBytes(lockPath, []);
        File.WriteAllBytes(
            Path.Combine(namespaceDirectory, SpaceRegistryFile.RegistryFileName),
            SpaceRegistryCodec.Serialize(new SpaceRegistryDocument(
                userScope,
                generation: 1,
                WriterCatalogState.Initialized,
                [],
                [])));

        await using LockHolder holder = StartLockHolder(root, lockPath);
        await holder.WaitReadyAsync(cancellationToken);

        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, userScope),
            new Win32RootIdentityResolver(),
            Guid.NewGuid());
        var catalog = new ManagedSpaceRelocationRecoveryCatalog(coordinator);
        Stopwatch elapsed = Stopwatch.StartNew();
        Task<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>> discovery =
            Task.Run(async () => await catalog.ListAsync(cancellationToken));

        await Task.Delay(250, cancellationToken);
        Assert.False(discovery.IsCompleted);
        await holder.ReleaseAsync(cancellationToken);
        IReadOnlyList<ManagedSpaceRelocationRecoverySummary> entries =
            await discovery.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

        Assert.Empty(entries);
        Assert.True(
            elapsed.Elapsed >= TimeSpan.FromMilliseconds(150),
            "Recovery discovery did not wait for the transient registry lock.");
    }

    [Fact]
    public async Task Control_lock_timeout_remains_an_io_failure()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.windows_required");
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string root = NewTestRoot();
        RegistryFixture fixture = CreateEmptyRegistry(root);
        await using LockHolder holder = StartLockHolder(root, fixture.LockPath);
        await holder.WaitReadyAsync(cancellationToken);
        var registry = new SpaceRegistryFile(
            new SpaceRegistryLocation(
                fixture.NamespaceDirectory,
                fixture.UserScope),
            new Win32RootIdentityResolver());
        Stopwatch elapsed = Stopwatch.StartNew();

        IOException exception = Assert.Throws<IOException>(() =>
            registry.OpenAdmissionSession(
                cancellationToken,
                TimeSpan.FromMilliseconds(250)));

        Assert.True((exception.HResult & 0xFFFF) is 32 or 33);
        Assert.True(
            elapsed.Elapsed >= TimeSpan.FromMilliseconds(200));
        Assert.True(
            elapsed.Elapsed < TimeSpan.FromSeconds(2));
        await holder.ReleaseAsync(cancellationToken);
    }

    [Fact]
    public async Task Control_lock_wait_honors_cancellation()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.windows_required");
        }

        CancellationToken testToken = TestContext.Current.CancellationToken;
        string root = NewTestRoot();
        RegistryFixture fixture = CreateEmptyRegistry(root);
        await using LockHolder holder = StartLockHolder(root, fixture.LockPath);
        await holder.WaitReadyAsync(testToken);
        var registry = new SpaceRegistryFile(
            new SpaceRegistryLocation(
                fixture.NamespaceDirectory,
                fixture.UserScope),
            new Win32RootIdentityResolver());
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(150));
        Stopwatch elapsed = Stopwatch.StartNew();

        Assert.Throws<OperationCanceledException>(() =>
            registry.OpenAdmissionSession(
                cancellation.Token,
                TimeSpan.FromSeconds(5)));

        Assert.True(
            elapsed.Elapsed >= TimeSpan.FromMilliseconds(100));
        Assert.True(
            elapsed.Elapsed < TimeSpan.FromSeconds(2));
        await holder.ReleaseAsync(testToken);
    }

    [Fact]
    public void Missing_control_lock_is_not_retried_as_contention()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.windows_required");
        }

        string root = NewTestRoot();
        RegistryFixture fixture = CreateEmptyRegistry(
            root,
            createLockFile: false);
        var registry = new SpaceRegistryFile(
            new SpaceRegistryLocation(
                fixture.NamespaceDirectory,
                fixture.UserScope),
            new Win32RootIdentityResolver());
        Stopwatch elapsed = Stopwatch.StartNew();

        Assert.Throws<FileNotFoundException>(() =>
            registry.OpenAdmissionSession(
                TestContext.Current.CancellationToken,
                TimeSpan.FromSeconds(2)));

        Assert.True(
            elapsed.Elapsed < TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task Concurrent_managed_admission_keeps_one_writer_and_reopens_after_release()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.windows_required");
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string root = NewTestRoot();
        ReadyRegistryFixture fixture = CreateReadyRegistry(root);
        await using LockHolder holder = StartLockHolder(
            root,
            fixture.Registry.LockPath);
        await holder.WaitReadyAsync(cancellationToken);
        var resolver = new Win32RootIdentityResolver();
        var firstCoordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                fixture.Registry.NamespaceDirectory,
                fixture.Registry.UserScope),
            resolver,
            Guid.NewGuid());
        var secondCoordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                fixture.Registry.NamespaceDirectory,
                fixture.Registry.UserScope),
            resolver,
            Guid.NewGuid());
        var start = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task<AcquisitionAttempt> first = Task.Run(async () =>
        {
            await start.Task;
            return await TryAcquireAsync(
                firstCoordinator,
                fixture.Context,
                cancellationToken);
        });
        Task<AcquisitionAttempt> second = Task.Run(async () =>
        {
            await start.Task;
            return await TryAcquireAsync(
                secondCoordinator,
                fixture.Context,
                cancellationToken);
        });
        start.SetResult();
        await Task.Delay(250, cancellationToken);
        await holder.ReleaseAsync(cancellationToken);
        AcquisitionAttempt[] attempts = await Task.WhenAll(first, second)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        AcquisitionAttempt winner = Assert.Single(
            attempts,
            attempt => attempt.Lease is not null);
        AcquisitionAttempt loser = Assert.Single(
            attempts,
            attempt => attempt.Lease is null);
        SpaceClaimException conflict = Assert.IsType<SpaceClaimException>(
            loser.Error);
        Assert.Equal(
            "space.claim_denied:ActiveWriterConflict",
            conflict.Code);

        await winner.Lease!.DisposeAsync();
        var reopenCoordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                fixture.Registry.NamespaceDirectory,
                fixture.Registry.UserScope),
            resolver,
            Guid.NewGuid());
        await using IRootClaimLease reopened =
            await reopenCoordinator.AcquireAsync(
                Request(fixture.Context),
                cancellationToken);
        Assert.Equal(
            fixture.Context.SpaceId,
            reopened.Context.SpaceId);
    }

    [Fact]
    public async Task Independent_clients_hold_and_close_different_spaces()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.windows_required");
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string root = NewTestRoot();
        TwoSpaceRegistryFixture fixture = CreateTwoSpaceRegistry(root);
        await using LockHolder holder = StartLockHolder(
            root,
            fixture.Registry.LockPath);
        await holder.WaitReadyAsync(cancellationToken);
        var resolver = new Win32RootIdentityResolver();
        var firstCoordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                fixture.Registry.NamespaceDirectory,
                fixture.Registry.UserScope),
            resolver,
            Guid.NewGuid());
        var secondCoordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                fixture.Registry.NamespaceDirectory,
                fixture.Registry.UserScope),
            resolver,
            Guid.NewGuid());
        var start = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task<AcquisitionAttempt> first = Task.Run(async () =>
        {
            await start.Task;
            return await TryAcquireAsync(
                firstCoordinator,
                fixture.First,
                cancellationToken);
        });
        Task<AcquisitionAttempt> second = Task.Run(async () =>
        {
            await start.Task;
            return await TryAcquireAsync(
                secondCoordinator,
                fixture.Second,
                cancellationToken);
        });
        start.SetResult();
        await Task.Delay(250, cancellationToken);
        await holder.ReleaseAsync(cancellationToken);
        AcquisitionAttempt[] attempts = await Task.WhenAll(first, second)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.All(attempts, attempt =>
        {
            Assert.NotNull(attempt.Lease);
            Assert.Null(attempt.Error);
        });
        IRootClaimLease firstLease = attempts[0].Lease!;
        IRootClaimLease secondLease = attempts[1].Lease!;
        Assert.NotEqual(
            firstLease.Reference.ClaimId,
            secondLease.Reference.ClaimId);
        var registry = new SpaceRegistryFile(
            new SpaceRegistryLocation(
                fixture.Registry.NamespaceDirectory,
                fixture.Registry.UserScope),
            resolver);
        using (SpaceRegistryFile.Session session =
               registry.OpenAdmissionSession(cancellationToken))
        {
            Assert.Equal(
                2,
                session.Document.WriterSessions.Count);
        }

        await firstLease.DisposeAsync();
        using (SpaceRegistryFile.Session session =
               registry.OpenAdmissionSession(cancellationToken))
        {
            WriterSessionRegistration remaining =
                Assert.Single(session.Document.WriterSessions);
            Assert.Equal(
                secondLease.Reference.ClaimId,
                remaining.Reference.LeaseId);
        }

        var reopenCoordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                fixture.Registry.NamespaceDirectory,
                fixture.Registry.UserScope),
            resolver,
            Guid.NewGuid());
        await using IRootClaimLease firstReopened =
            await reopenCoordinator.AcquireAsync(
                Request(fixture.First),
                cancellationToken);
        await using IRootClaimLease secondStillOpen =
            secondLease;
        Assert.Equal(
            fixture.First.SpaceId,
            firstReopened.Context.SpaceId);
        Assert.Equal(
            fixture.Second.SpaceId,
            secondStillOpen.Context.SpaceId);
    }

    private static async Task<AcquisitionAttempt> TryAcquireAsync(
        JsonRootClaimCoordinator coordinator,
        SpaceContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            IRootClaimLease lease = await coordinator.AcquireAsync(
                Request(context),
                cancellationToken);
            return new AcquisitionAttempt(lease, null);
        }
        catch (Exception exception)
        {
            return new AcquisitionAttempt(null, exception);
        }
    }

    private static RootClaimRequest Request(SpaceContext context) =>
        new(
            context,
            RootClaimOperation.OpenExistingSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly,
            []);

    private static string NewTestRoot()
    {
        string root = Path.Combine(
            WorkspaceRoot(),
            ".cache",
            "tmp",
            "w1-registry-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static RegistryFixture CreateEmptyRegistry(
        string root,
        bool createLockFile = true)
    {
        string namespaceDirectory = Path.Combine(root, "namespace");
        Directory.CreateDirectory(namespaceDirectory);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string userScope = identity.User?.Value
            ?? throw new InvalidOperationException(
                "test.user_scope_required");
        string lockPath = Path.Combine(
            namespaceDirectory,
            SpaceRegistryFile.LockFileName);
        if (createLockFile)
        {
            File.WriteAllBytes(lockPath, []);
        }

        File.WriteAllBytes(
            Path.Combine(
                namespaceDirectory,
                SpaceRegistryFile.RegistryFileName),
            SpaceRegistryCodec.Serialize(new SpaceRegistryDocument(
                userScope,
                generation: 1,
                WriterCatalogState.Initialized,
                [],
                [])));
        return new RegistryFixture(
            namespaceDirectory,
            lockPath,
            userScope);
    }

    private static ReadyRegistryFixture CreateReadyRegistry(string root)
    {
        RegistryFixture registry = CreateEmptyRegistry(root);
        ReadySpace ready = CreateReadySpace(
            root,
            "space",
            "W1 concurrent startup");
        File.WriteAllBytes(
            Path.Combine(
                registry.NamespaceDirectory,
                SpaceRegistryFile.RegistryFileName),
            SpaceRegistryCodec.Serialize(new SpaceRegistryDocument(
                registry.UserScope,
                generation: 1,
                WriterCatalogState.Initialized,
                [ready.Ownership],
                [])));
        return new ReadyRegistryFixture(
            registry,
            ready.Context);
    }

    private static TwoSpaceRegistryFixture CreateTwoSpaceRegistry(
        string root)
    {
        RegistryFixture registry = CreateEmptyRegistry(root);
        ReadySpace first = CreateReadySpace(
            root,
            "space-a",
            "W1 space A");
        ReadySpace second = CreateReadySpace(
            root,
            "space-b",
            "W1 space B");
        File.WriteAllBytes(
            Path.Combine(
                registry.NamespaceDirectory,
                SpaceRegistryFile.RegistryFileName),
            SpaceRegistryCodec.Serialize(new SpaceRegistryDocument(
                registry.UserScope,
                generation: 1,
                WriterCatalogState.Initialized,
                [first.Ownership, second.Ownership],
                [])));
        return new TwoSpaceRegistryFixture(
            registry,
            first.Context,
            second.Context);
    }

    private static ReadySpace CreateReadySpace(
        string root,
        string leaf,
        string displayName)
    {
        string spaceRoot = Path.Combine(root, leaf);
        Directory.CreateDirectory(spaceRoot);
        foreach (string child in new[]
                 {
                     SpaceDescriptorContract.DatabaseDirectory,
                     SpaceDescriptorContract.LibraryDirectory,
                     SpaceDescriptorContract.InboxDirectory,
                     SpaceDescriptorContract.WorkDirectory,
                     SpaceDescriptorContract.SoftwareDirectory,
                     SpaceDescriptorContract.CacheDirectory,
                     SpaceDescriptorContract.LogsDirectory
                 })
        {
            Directory.CreateDirectory(Path.Combine(spaceRoot, child));
        }

        SpaceId spaceId = new(Guid.NewGuid());
        byte[] descriptorBytes = SpaceDescriptorCodec.Serialize(
            new SpaceDescriptor(spaceId, displayName));
        File.WriteAllBytes(
            Path.Combine(
                spaceRoot,
                SpaceDescriptorContract.RelativeFileName),
            descriptorBytes);
        string descriptorHash =
            SpaceDescriptorCodec.ComputeRawSha256(descriptorBytes);
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle rootHandle = resolver.Resolve(spaceRoot);
        RootIdentitySnapshot rootIdentity = rootHandle.Snapshot;
        var context = new SpaceContext(
            new SpaceDescriptor(spaceId, displayName),
            rootIdentity,
            descriptorHash);
        var initializer = new RootClaimLeaseReference(
            Guid.NewGuid(),
            Guid.NewGuid(),
            spaceId,
            rootIdentity.Identity);
        File.WriteAllText(
            Path.Combine(spaceRoot, SpaceCreationIntent.FileName),
            string.Join(
                '\n',
                "tracefold-space-initialization:1",
                "ready",
                spaceId.ToString(),
                rootIdentity.Identity.VolumeSerialNumber.ToString("X16"),
                rootIdentity.Identity.FileId,
                descriptorHash,
                initializer.ClaimId.ToString("D"),
                initializer.ProcessEpoch.ToString("D"),
                string.Empty),
            new UTF8Encoding(false));
        var ownership = new SpaceRootRegistration(
            spaceId,
            rootIdentity.CanonicalPath,
            rootIdentity.Identity,
            descriptorHash);
        return new ReadySpace(context, ownership);
    }

    private static LockHolder StartLockHolder(
        string root,
        string lockPath)
    {
        string readyPath = Path.Combine(root, "lock-ready");
        string releasePath = Path.Combine(root, "lock-release");
        string powerShell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32",
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        Assert.True(File.Exists(powerShell));

        const string script = """
            $stream = [System.IO.File]::Open(
                $env:W1_TEST_LOCK,
                [System.IO.FileMode]::Open,
                [System.IO.FileAccess]::ReadWrite,
                [System.IO.FileShare]::None)
            try {
                [System.IO.File]::WriteAllText($env:W1_TEST_READY, 'ready')
                while (-not [System.IO.File]::Exists($env:W1_TEST_RELEASE)) {
                    [System.Threading.Thread]::Sleep(10)
                }
            }
            finally {
                $stream.Dispose()
            }
            """;
        var startInfo = new ProcessStartInfo
        {
            FileName = powerShell,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = root
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(
            Encoding.Unicode.GetBytes(script)));
        startInfo.Environment["W1_TEST_LOCK"] = lockPath;
        startInfo.Environment["W1_TEST_READY"] = readyPath;
        startInfo.Environment["W1_TEST_RELEASE"] = releasePath;
        Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "test.lock_holder_not_started");
        return new LockHolder(
            process,
            readyPath,
            releasePath);
    }

    private static string WorkspaceRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null
            && !Directory.Exists(Path.Combine(current.FullName, ".git"))
            && !File.Exists(Path.Combine(current.FullName, ".git")))
        {
            current = current.Parent;
        }

        return current?.FullName
            ?? throw new InvalidOperationException(
                "test.workspace_required");
    }

    private sealed record RegistryFixture(
        string NamespaceDirectory,
        string LockPath,
        string UserScope);

    private sealed record ReadyRegistryFixture(
        RegistryFixture Registry,
        SpaceContext Context);

    private sealed record TwoSpaceRegistryFixture(
        RegistryFixture Registry,
        SpaceContext First,
        SpaceContext Second);

    private sealed record ReadySpace(
        SpaceContext Context,
        SpaceRootRegistration Ownership);

    private sealed record AcquisitionAttempt(
        IRootClaimLease? Lease,
        Exception? Error);

    private sealed class LockHolder(
        Process process,
        string readyPath,
        string releasePath) : IAsyncDisposable
    {
        public async Task WaitReadyAsync(CancellationToken cancellationToken)
        {
            await WaitForPathAsync(
                readyPath,
                TimeSpan.FromSeconds(5),
                cancellationToken);
        }

        public async Task ReleaseAsync(CancellationToken cancellationToken)
        {
            await File.WriteAllTextAsync(
                releasePath,
                "release",
                cancellationToken);
            await process.WaitForExitAsync(cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            Assert.Equal(0, process.ExitCode);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!File.Exists(releasePath))
                {
                    await File.WriteAllTextAsync(releasePath, "release");
                }

                using var timeout = new CancellationTokenSource(
                    TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(timeout.Token);
            }
            catch
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
            finally
            {
                process.Dispose();
            }
        }

        private static async Task WaitForPathAsync(
            string path,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            while (!File.Exists(path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (elapsed.Elapsed >= timeout)
                {
                    throw new TimeoutException(
                        "test.lock_holder_ready_timeout");
                }

                await Task.Delay(10, cancellationToken);
            }
        }
    }
}
