using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

/// <summary>Pure supplied-capability failure definitions; no mkdir, Native, DB or filesystem proof.</summary>
public sealed class ComicDirectoryStagerPolicyTests
{
    [Fact]
    public async Task Precancel_does_not_request_an_operation_or_touch_source()
    {
        var operations = new RefuseOperations();
        var stager = ComicDirectoryStager.ForManaged(operations, new RefuseReader());
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        ComicDirectoryStagingException failure = await Assert.ThrowsAsync<ComicDirectoryStagingException>(() =>
            stager.StageAsync(Source(), Manifest(1), cancellation.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(failure.PrimaryFailure);
        Assert.Equal(0, operations.Calls);
        Assert.Empty(failure.KnownOwnedChildren);
    }

    [Fact]
    public async Task Budget_failure_is_before_capability_mint_or_target_creation()
    {
        var operations = new RefuseOperations();
        var limits = new ComicDirectoryReadLimits { MaximumPageBytes = 33, MaximumTotalFileBytes = 33 };
        var stager = ComicDirectoryStager.ForManaged(operations, new RefuseReader(), limits: limits);

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() =>
            stager.StageAsync(Source(), Manifest(34), TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.ArchiveLimit, failure.Code);
        Assert.Equal(0, operations.Calls);
    }

    [Fact]
    public async Task Operation_creation_failure_keeps_typed_commit_facts_and_does_not_fallback_to_a_path()
    {
        var primary = new IOException("fixture.operation_primary");
        var receipt = new ManagedWorkRootCreationException("promotion", true, null, [], primary);
        var operations = new RefuseOperations { Failure = receipt };
        var stager = ComicDirectoryStager.ForManaged(operations, new RefuseReader());

        ComicDirectoryStagingException failure = await Assert.ThrowsAsync<ComicDirectoryStagingException>(() =>
            stager.StageAsync(Source(), Manifest(1), TestContext.Current.CancellationToken));

        Assert.Same(receipt, failure.PrimaryFailure);
        Assert.Same(receipt.FailureFacts, failure.SpacesFacts);
        Assert.Null(failure.OuterRoot);
        Assert.Null(failure.PayloadRoot);
        Assert.Empty(failure.KnownOwnedChildren);
        Assert.Equal(1, operations.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Acquired_use_is_owned_before_root_getter_and_unknown_release_retains_exact_use(bool legacy, bool releaseFails)
    {
        var getterFailure = new IOException("fixture.root_getter_failure");
        var releaseFailure = new IOException("fixture.release_failure");
        SuppliedUse use;
        ComicDirectoryStager stager;
        if (legacy)
        {
            var value = new SuppliedLegacyUse { RootFailure = getterFailure, ReleaseFailure = releaseFails ? releaseFailure : null };
            use = value; stager = ComicDirectoryStager.ForLegacy(new ReturnLegacy(value), new RefuseReader());
        }
        else
        {
            var value = new SuppliedManagedUse { RootFailure = getterFailure, ReleaseFailure = releaseFails ? releaseFailure : null };
            use = value; stager = ComicDirectoryStager.ForManaged(new ReturnManaged(value), new RefuseReader());
        }

        ComicDirectoryStagingException failure = await Assert.ThrowsAsync<ComicDirectoryStagingException>(() =>
            stager.StageAsync(Source(), Manifest(1), TestContext.Current.CancellationToken));

        Assert.Same(getterFailure, failure.PrimaryFailure);
        Assert.Equal(use.OperationId, failure.OperationId);
        Assert.Null(failure.OuterRoot); Assert.Null(failure.PayloadRoot);
        Assert.Empty(failure.KnownOwnedChildren); Assert.Equal(1, use.DisposeCalls);
        if (releaseFails)
        {
            Assert.Null(failure.OperationReleased);
            Assert.Same(releaseFailure, Assert.Single(failure.CleanupFailures));
            Assert.Same(use, failure.RetainedOperationUse);
        }
        else
        {
            Assert.True(failure.OperationReleased);
            Assert.Empty(failure.CleanupFailures); Assert.Null(failure.RetainedOperationUse);
        }
    }

    [Fact]
    public async Task Empty_children_release_failure_reports_release_phase_without_losing_primary()
    {
        var primary = new IOException("fixture.only_release_failed");
        var use = new SuppliedManagedUse { ReleaseFailure = primary };
        var operation = new ComicStageOperation(use, use.OperationId, use.Root, true);
        var lease = new ComicDirectoryStagingLease(operation, Manifest(1), new RefuseProbe());

        ComicDirectoryStagingException failure = await Assert.ThrowsAsync<ComicDirectoryStagingException>(
            () => lease.DisposeAsync().AsTask());

        Assert.Equal(ComicDirectoryStagePhase.ReleaseOperation, failure.Phase);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Empty(failure.CleanupFailures); Assert.Empty(failure.KnownOwnedChildren);
        Assert.True(failure.ChildrenCleaned); Assert.Null(failure.OperationReleased);
        Assert.Same(use, failure.RetainedOperationUse); Assert.Equal(1, use.DisposeCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Incoming_uses_only_exact_library_mint_and_preserves_its_failure(bool managed)
    {
        var primary = new IOException("fixture.library_not_admitted");
        var operations = new IncomingOperations(null, primary);
        string library = Path.Combine(AppContext.BaseDirectory, "never-opened-library");
        ComicDirectoryStager stager = managed
            ? ComicDirectoryStager.ForManagedLibraryIncoming(operations, new RefuseReader(), library, new RefuseProbe())
            : ComicDirectoryStager.ForLegacyLibraryIncoming(operations, new RefuseReader(), library, new RefuseProbe());

        ComicDirectoryStagingException failure = await Assert.ThrowsAsync<ComicDirectoryStagingException>(() =>
            stager.StageAsync(Source(), Manifest(1), static (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken));

        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(library, operations.LibraryRequest);
        Assert.Equal(managed ? 1 : 0, operations.ManagedCalls);
        Assert.Equal(managed ? 0 : 1, operations.LegacyCalls);
        Assert.Empty(failure.KnownOwnedChildren);
        Assert.Null(failure.OperationId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Incoming_rejects_a_temporary_use_before_any_source_probe_and_releases_that_exact_use(bool managed)
    {
        SuppliedUse use = managed ? new SuppliedManagedUse() : new SuppliedLegacyUse();
        var operations = new IncomingOperations(use, new InvalidOperationException("fixture.wrong_mint"));
        string library = Path.Combine(AppContext.BaseDirectory, "never-opened-library");
        ComicDirectoryStager stager = managed
            ? ComicDirectoryStager.ForManagedLibraryIncoming(operations, new RefuseReader(), library, new RefuseProbe())
            : ComicDirectoryStager.ForLegacyLibraryIncoming(operations, new RefuseReader(), library, new RefuseProbe());

        ComicDirectoryStagingException failure = await Assert.ThrowsAsync<ComicDirectoryStagingException>(() =>
            stager.StageAsync(Source(), Manifest(1), static (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.ContextMismatch, Assert.IsType<ComicException>(failure.PrimaryFailure).Code);
        Assert.Equal(use.OperationId, failure.OperationId);
        Assert.Equal(1, use.DisposeCalls);
        Assert.True(failure.OperationReleased);
        Assert.Empty(failure.KnownOwnedChildren);
    }

    private sealed class IncomingOperations(IAsyncDisposable? use, Exception failure) : IManagedSpaceOperations, ILegacySpaceOperations
    {
        public int ManagedCalls { get; private set; }
        public int LegacyCalls { get; private set; }
        public string? LibraryRequest { get; private set; }
        ValueTask<IManagedSpaceOperation> IManagedSpaceOperations.CreateOwnedLibraryIncomingRootAsync(
            string existingLibraryRoot, CancellationToken cancellationToken)
        {
            ManagedCalls++; LibraryRequest = existingLibraryRoot;
            return use is IManagedSpaceOperation managed ? ValueTask.FromResult(managed) : throw failure;
        }
        ValueTask<ILegacySpaceOperation> ILegacySpaceOperations.CreateOwnedLibraryIncomingRootAsync(
            string existingLibraryRoot, CancellationToken cancellationToken)
        {
            LegacyCalls++; LibraryRequest = existingLibraryRoot;
            return use is ILegacySpaceOperation legacy ? ValueTask.FromResult(legacy) : throw failure;
        }
        ValueTask<IManagedSpaceOperation> IManagedSpaceOperations.CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose, CancellationToken cancellationToken) => throw new InvalidOperationException("fixture.unexpected_work");
        ValueTask<ILegacySpaceOperation> ILegacySpaceOperations.CreateOwnedWorkRootAsync(
            LegacyWorkRootPurpose purpose, CancellationToken cancellationToken) => throw new InvalidOperationException("fixture.unexpected_work");
        ValueTask<IManagedSpaceOperation> IManagedSpaceOperations.CreateOwnedBackupRootAsync(
            string existingDestinationParent, CancellationToken cancellationToken) => throw new InvalidOperationException("fixture.unexpected_backup");
        ValueTask<ILegacySpaceOperation> ILegacySpaceOperations.CreateOwnedBackupRootAsync(
            string existingDestinationParent, CancellationToken cancellationToken) => throw new InvalidOperationException("fixture.unexpected_backup");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Incoming_requires_explicit_pre_copy_callback_before_even_requesting_an_operation(bool managed)
    {
        var operations = new IncomingOperations(null, new InvalidOperationException("fixture.must_not_mint"));
        string library = Path.Combine(AppContext.BaseDirectory, "never-opened-library");
        ComicDirectoryStager stager = managed
            ? ComicDirectoryStager.ForManagedLibraryIncoming(operations, new RefuseReader(), library, new RefuseProbe())
            : ComicDirectoryStager.ForLegacyLibraryIncoming(operations, new RefuseReader(), library, new RefuseProbe());

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() =>
            stager.StageAsync(Source(), Manifest(1), TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.ContextMismatch, failure.Code);
        Assert.Equal(0, operations.ManagedCalls); Assert.Equal(0, operations.LegacyCalls);
    }

    private static ComicSourceLocation Source() => new(ComicSourceKind.ImageDirectory,
        Path.Combine(AppContext.BaseDirectory, "never-opened-source"));
    private static ComicSourceManifest Manifest(long length)
    {
        string sha = new('A', 64);
        return ComicSourceManifest.FromDirectory([new("1.png", length, sha)], [],
            [new(ComicDirectoryIdentity.PageId("1.png", sha), "1.png", 0, ComicImageFormat.Png, length, sha, 1, 1, null)]);
    }
    private sealed class RefuseOperations : IManagedSpaceOperations
    {
        public int Calls { get; private set; }
        public Exception Failure { get; init; } = new InvalidOperationException("fixture.unexpected_operation");
        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(ManagedWorkRootPurpose purpose, CancellationToken cancellationToken)
        { Calls++; throw Failure; }
        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("fixture.unexpected_backup");
    }
    private sealed class RefuseReader : IComicDirectoryReader
    {
        public Task<ComicSourceManifest> IndexAsync(string fullDirectoryPath, IReadOnlyList<string>? importPageOrder,
            CancellationToken cancellationToken) => throw new InvalidOperationException("fixture.unexpected_source_read");
        public Task<IComicSourceSession> OpenAsync(string fullDirectoryPath, ComicSourceManifest expected,
            CancellationToken cancellationToken) => throw new InvalidOperationException("fixture.unexpected_source_open");
    }
    private class SuppliedUse : IAsyncDisposable, IDisposable
    {
        public Guid OperationId { get; } = Guid.NewGuid();
        public Exception? RootFailure { get; init; }
        public Exception? ReleaseFailure { get; init; }
        public int DisposeCalls { get; private set; }
        public RootIdentitySnapshot Root => RootFailure is null
            ? new(new RootIdentity(1, "00000000000000000000000000000001"), Path.GetFullPath(AppContext.BaseDirectory), [], true)
            : throw RootFailure;
        public void Dispose() { DisposeCalls++; if (ReleaseFailure is not null) throw ReleaseFailure; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
    private sealed class SuppliedManagedUse : SuppliedUse, IManagedSpaceOperation
    { public ManagedWorkRootPurpose Purpose => ManagedWorkRootPurpose.TemporaryWork; }
    private sealed class SuppliedLegacyUse : SuppliedUse, ILegacySpaceOperation
    { public LegacyWorkRootPurpose Purpose => LegacyWorkRootPurpose.TemporaryWork; }
    private sealed class ReturnManaged(SuppliedManagedUse use) : IManagedSpaceOperations
    {
        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(ManagedWorkRootPurpose purpose, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IManagedSpaceOperation>(use);
        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("fixture.unexpected_backup");
    }
    private sealed class ReturnLegacy(SuppliedLegacyUse use) : ILegacySpaceOperations
    {
        public ValueTask<ILegacySpaceOperation> CreateOwnedWorkRootAsync(LegacyWorkRootPurpose purpose, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ILegacySpaceOperation>(use);
        public ValueTask<ILegacySpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("fixture.unexpected_backup");
    }
    private sealed class RefuseProbe : IRootIdentityProbe
    { public RootIdentityProbeResult Probe(string path) => throw new InvalidOperationException("fixture.unexpected_native_probe"); }
}
