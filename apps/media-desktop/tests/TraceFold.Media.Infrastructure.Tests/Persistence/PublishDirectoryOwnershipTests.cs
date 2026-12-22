using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Comics;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class PublishDirectoryOwnershipTests
{
    [Fact]
    public async Task Lease_rejects_a_same_content_payload_replacement_before_callback()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string template = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "template")).FullName;
        await File.WriteAllBytesAsync(
            Path.Combine(template, "1.png"),
            ComicFixtures.Png(),
            token);
        ComicSourceManifest manifest =
            await new DirectoryComicSourceReader().IndexOriginalAsync(
                template,
                null,
                token);
        string operationRoot = Directory.CreateDirectory(
            Path.Combine(
                fixture.Path,
                $".tracefold-work-{Guid.NewGuid():N}")).FullName;
        RootIdentitySnapshot root;
        using (IRootIdentityHandle handle =
            new Win32RootIdentityResolver().Resolve(operationRoot))
        {
            root = handle.Snapshot;
        }

        var use = new RealRootManagedOperation(root);
        var operation = new ComicStageOperation(
            use,
            use.OperationId,
            root,
            true);
        var lease = new ComicDirectoryStagingLease(
            operation,
            manifest,
            new Win32RootIdentityResolver());
        try
        {
            lease.SetOuterGuard(
                new Win32RootIdentityResolver().Probe(operationRoot));
            lease.CreateDirectory(lease.PayloadPath);
            await File.WriteAllBytesAsync(
                Path.Combine(lease.PayloadPath, "1.png"),
                ComicFixtures.Png(),
                token);
            lease.Verified = true;

            string owned = Path.Combine(
                root.CanonicalPath,
                "original-owned-payload");
            Directory.Move(lease.PayloadPath, owned);
            Directory.CreateDirectory(lease.PayloadPath);
            await File.WriteAllBytesAsync(
                Path.Combine(lease.PayloadPath, "1.png"),
                ComicFixtures.Png(),
                token);

            bool invoked = false;
            ComicException failure =
                await Assert.ThrowsAsync<ComicException>(
                    () => lease.RunVerifiedPublishAsync(
                        Guid.NewGuid(),
                        (_, _) =>
                        {
                            invoked = true;
                            return Task.FromResult(true);
                        },
                        token));

            Assert.Equal(ComicErrorCode.SourceChanged, failure.Code);
            Assert.False(invoked);
            Assert.True(Directory.Exists(owned));
            Assert.True(Directory.Exists(lease.PayloadPath));
        }
        finally
        {
            try
            {
                await lease.DisposeAsync();
            }
            catch (ComicDirectoryStagingException)
            {
                // The deliberate replacement is retained; release is still completed.
            }

            if (!use.Disposed)
                use.Dispose();
        }
    }

    [Fact]
    public async Task Lease_binds_distinct_stage_and_ingest_ids_once()
    {
        using TestDirectory fixture = TestDirectory.Create();
        string operationRoot = Directory.CreateDirectory(
            Path.Combine(
                fixture.Path,
                $".tracefold-work-{Guid.NewGuid():N}")).FullName;
        RootIdentitySnapshot root;
        using (IRootIdentityHandle handle =
            new Win32RootIdentityResolver().Resolve(operationRoot))
        {
            root = handle.Snapshot;
        }

        var use = new RealRootManagedOperation(root);
        var operation = new ComicStageOperation(
            use,
            use.OperationId,
            root,
            true);
        var lease = new ComicDirectoryStagingLease(
            operation,
            ManifestForIdentityTest(),
            new Win32RootIdentityResolver());
        try
        {
            lease.SetOuterGuard(
                new Win32RootIdentityResolver().Probe(operationRoot));
            lease.CreateDirectory(lease.PayloadPath);
            lease.Verified = true;
            Guid ingestOperationId = Guid.NewGuid();
            ComicSourcePublishProof? observed = null;

            await lease.RunVerifiedPublishAsync(
                ingestOperationId,
                (proof, _) =>
                {
                    observed = proof;
                    return Task.FromResult(true);
                },
                TestContext.Current.CancellationToken);

            ComicSourcePublishProof proof =
                Assert.IsType<ComicSourcePublishProof>(observed);
            Assert.Equal(
                lease.OperationId,
                proof.Staged.StageOperationId);
            Assert.Equal(
                ingestOperationId,
                proof.IngestOperationId);
            Assert.Same(lease.Staged, proof.Staged);
            bool reboundCallback = false;
            ComicException rebound =
                await Assert.ThrowsAsync<ComicException>(
                    () => lease.RunVerifiedPublishAsync(
                        Guid.NewGuid(),
                        (_, _) =>
                        {
                            reboundCallback = true;
                            return Task.FromResult(true);
                        },
                        TestContext.Current.CancellationToken));
            Assert.Equal(ComicErrorCode.ContextMismatch, rebound.Code);
            Assert.False(reboundCallback);
        }
        finally
        {
            await lease.DisposeAsync();
            if (!use.Disposed)
                use.Dispose();
        }
    }

    [Fact]
    public async Task Publish_rejects_capability_bound_to_another_ingest_operation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        (LibraryFolders folders, string staged, ComicSourceManifest expected) =
            await CreateStagedAsync(fixture, token);
        var capability = new MismatchedProofCapability(
            new StagedComicSource(
                StageOperationIdFrom(staged),
                staged,
                expected));
        var storage = new ControlledMediaStorage(new NoOpHasher());

        await Assert.ThrowsAsync<StorageIntegrityException>(
            () => storage.PublishDirectoryAsync(
                Guid.NewGuid(),
                folders,
                capability,
                "foreign-volume",
                token));

        Assert.True(Directory.Exists(staged));
        Assert.False(Directory.Exists(
            Path.Combine(folders.LibraryDirectory, "foreign-volume")));
    }

    [Fact]
    public async Task Publish_rejects_a_staging_path_with_an_unrelated_nonempty_id()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        (LibraryFolders folders, string staged, ComicSourceManifest expected) =
            await CreateStagedAsync(fixture, token);
        Guid ingestOperationId = Guid.NewGuid();
        var capability = new TestStagingCapability(
            new StagedComicSource(
                Guid.NewGuid(),
                staged,
                expected),
            ingestOperationId);

        await Assert.ThrowsAsync<StorageIntegrityException>(
            () => new ControlledMediaStorage(new NoOpHasher())
                .PublishDirectoryAsync(
                    ingestOperationId,
                    folders,
                    capability,
                    "wrong-id-volume",
                    token));

        Assert.True(Directory.Exists(staged));
        Assert.False(Directory.Exists(
            Path.Combine(folders.LibraryDirectory, "wrong-id-volume")));
    }

    [Fact]
    public async Task Publish_does_not_roll_back_a_replaced_target_tree()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        (LibraryFolders folders, string staged, ComicSourceManifest expected) =
            await CreateStagedAsync(fixture, token);
        string target = Path.Combine(
            CanonicalRoot(folders.LibraryDirectory),
            "swapped-volume");
        string displaced = Path.Combine(
            CanonicalRoot(folders.LibraryDirectory),
            "displaced-owned-volume");
        var probe = new SwapAfterMoveProbe(target, displaced);
        var storage = new ControlledMediaStorage(
            new NoOpHasher(),
            probe);
        Guid ingestOperationId = Guid.NewGuid();
        var capability = new TestStagingCapability(
            new StagedComicSource(
                StageOperationIdFrom(staged),
                staged,
                expected),
            ingestOperationId);

        StorageIntegrityException exception =
            await Assert.ThrowsAsync<StorageIntegrityException>(
                () => storage.PublishDirectoryAsync(
                    ingestOperationId,
                    folders,
                    capability,
                    "swapped-volume",
                    token));

        Assert.True(probe.Swapped);
        Assert.False(Directory.Exists(staged));
        Assert.True(Directory.Exists(displaced));
        Assert.True(File.Exists(Path.Combine(displaced, "1.png")));
        Assert.True(Directory.Exists(target));
        Assert.True(File.Exists(Path.Combine(target, "foreign.txt")));
        Assert.Equal(
            "TargetOwnershipUnknown",
            Assert.IsType<string>(
                exception.Data[
                    "comic.directory_publish_rollback_state"]));
    }

    [Fact]
    public async Task Same_content_foreign_work_tree_is_not_an_owned_payload()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string inbox = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "inbox")).FullName;
        string library = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "library")).FullName;
        string work = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "work")).FullName;
        Guid stageOperationId = Guid.NewGuid();
        string stageRoot = Directory.CreateDirectory(
            Path.Combine(work, $".tracefold-work-{stageOperationId:N}"))
            .FullName;
        string payload = Path.Combine(stageRoot, "directory-payload");
        string first = Directory.CreateDirectory(payload).FullName;
        byte[] image = ComicFixtures.Png();
        await File.WriteAllBytesAsync(
            Path.Combine(first, "1.png"),
            image,
            token);
        ComicSourceManifest manifest =
            await new DirectoryComicSourceReader().IndexOriginalAsync(
                first,
                null,
                token);
        RootIdentity firstIdentity;
        RootIdentity workIdentity;
        using (RootIdentityProbeResult firstProbe =
            new Win32RootIdentityResolver().Probe(first))
        using (RootIdentityProbeResult workProbe =
            new Win32RootIdentityResolver().Probe(stageRoot))
        {
            Assert.Equal(
                RootIdentityProbeState.VerifiedExistingDirectory,
                firstProbe.State);
            Assert.Equal(
                RootIdentityProbeState.VerifiedExistingDirectory,
                workProbe.State);
            firstIdentity = Assert.IsType<RootIdentity>(
                firstProbe.Handle?.Snapshot.Identity);
            workIdentity = Assert.IsType<RootIdentity>(
                workProbe.Handle?.Snapshot.Identity);
        }

        string displaced = Path.Combine(stageRoot, "original-owned-payload");
        Directory.Move(first, displaced);
        string foreign = Directory.CreateDirectory(payload).FullName;
        await File.WriteAllBytesAsync(
            Path.Combine(foreign, "1.png"),
            image,
            token);
        using RootIdentityProbeResult foreignProbe =
            new Win32RootIdentityResolver().Probe(foreign);
        Assert.Equal(
            RootIdentityProbeState.VerifiedExistingDirectory,
            foreignProbe.State);
        Assert.NotEqual(
            firstIdentity,
            Assert.IsType<RootIdentity>(
                foreignProbe.Handle?.Snapshot.Identity));
        Guid ingestOperationId = Guid.NewGuid();
        var capability = new FixedProofCapability(
            new StagedComicSource(
                stageOperationId,
                foreign,
                manifest),
            ingestOperationId,
            workIdentity,
            firstIdentity);

        await Assert.ThrowsAsync<StorageIntegrityException>(
            () => new ControlledMediaStorage(new NoOpHasher())
                .PublishDirectoryAsync(
                    ingestOperationId,
                    new LibraryFolders(inbox, library, work),
                    capability,
                    "wrong-owner-volume",
                    token));

        Assert.True(Directory.Exists(displaced));
        Assert.True(Directory.Exists(foreign));
        Assert.Equal(
            Path.GetFullPath(payload),
            Path.GetFullPath(foreign));
        Assert.False(Directory.Exists(
            Path.Combine(library, "wrong-owner-volume")));
    }

    [Fact]
    public async Task Publish_keeps_a_target_whose_contents_changed_after_the_move()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        (LibraryFolders folders, string staged, ComicSourceManifest expected) =
            await CreateStagedAsync(fixture, token);
        string target = Path.Combine(
            CanonicalRoot(folders.LibraryDirectory),
            "mutated-volume");
        var probe = new MutateAfterMoveProbe(target);
        var storage = new ControlledMediaStorage(
            new NoOpHasher(),
            probe);
        Guid ingestOperationId = Guid.NewGuid();
        var capability = new TestStagingCapability(
            new StagedComicSource(
                StageOperationIdFrom(staged),
                staged,
                expected),
            ingestOperationId);

        StorageIntegrityException exception =
            await Assert.ThrowsAsync<StorageIntegrityException>(
                () => storage.PublishDirectoryAsync(
                    ingestOperationId,
                    folders,
                    capability,
                    "mutated-volume",
                    token));

        Assert.True(probe.Mutated);
        Assert.False(Directory.Exists(staged));
        Assert.True(Directory.Exists(target));
        Assert.True(File.Exists(Path.Combine(target, "foreign.txt")));
        Assert.Equal(
            "TargetPayloadChanged",
            Assert.IsType<string>(
                exception.Data[
                    "comic.directory_publish_rollback_state"]));
        Assert.True(exception.Data[
            "comic.directory_publish_move_returned"] is true);
    }

    private static async Task<(
        LibraryFolders Folders,
        string Staged,
        ComicSourceManifest Manifest)>
        CreateStagedAsync(
            TestDirectory fixture,
            CancellationToken cancellationToken)
    {
        string inbox = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "inbox")).FullName;
        string library = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "library")).FullName;
        string work = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "work")).FullName;
        Guid stageOperationId = Guid.NewGuid();
        string staged = Directory.CreateDirectory(
            Path.Combine(
                work,
                $".tracefold-work-{stageOperationId:N}",
                "directory-payload")).FullName;
        await File.WriteAllBytesAsync(
            Path.Combine(staged, "1.png"),
            ComicFixtures.Png(),
            cancellationToken);
        ComicSourceManifest manifest =
            await new DirectoryComicSourceReader().IndexOriginalAsync(
                staged,
                null,
                cancellationToken);
        return (
            new LibraryFolders(inbox, library, work),
            staged,
            manifest);
    }

    private static Guid StageOperationIdFrom(string staged)
    {
        string leaf = Path.GetFileName(Path.GetDirectoryName(staged)!);
        const string prefix = ".tracefold-work-";
        Assert.StartsWith(
            prefix,
            leaf,
            StringComparison.OrdinalIgnoreCase);
        return Guid.ParseExact(leaf[prefix.Length..], "N");
    }

    private static string CanonicalRoot(string path)
    {
        using IRootIdentityHandle handle =
            new Win32RootIdentityResolver().Resolve(path);
        return handle.Snapshot.CanonicalPath;
    }

    private static ComicSourceManifest ManifestForIdentityTest()
    {
        string hash = new('A', 64);
        return ComicSourceManifest.FromDirectory(
            [new ComicDirectoryFile("1.png", 1, hash)],
            [],
            [
                new ComicContentPage(
                    ComicDirectoryIdentity.PageId("1.png", hash),
                    "1.png",
                    0,
                    ComicImageFormat.Png,
                    1,
                    hash,
                    1,
                    1,
                    null)
            ]);
    }

    private sealed class RealRootManagedOperation(
        RootIdentitySnapshot root) : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();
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

    private sealed class TestStagingCapability(
        StagedComicSource staged,
        Guid ingestOperationId) : IComicSourceStagingCapability
    {
        private readonly Guid _boundIngestOperationId =
            ingestOperationId;

        public StagedComicSource Staged { get; } = staged;

        public async Task<TResult> RunVerifiedPublishAsync<TResult>(
            Guid requestedIngestOperationId,
            Func<ComicSourcePublishProof, CancellationToken, Task<TResult>>
                publish,
            CancellationToken cancellationToken)
        {
            if (requestedIngestOperationId != _boundIngestOperationId)
                throw new InvalidOperationException(
                    "The staging capability is bound to another ingest operation.");
            string workRoot = Path.GetDirectoryName(Staged.FullPath)
                ?? throw new IOException(
                    "The staged comic operation root is unavailable.");
            RootIdentity workIdentity;
            RootIdentity payloadIdentity;
            using (RootIdentityProbeResult workResult =
                new Win32RootIdentityResolver().Probe(workRoot))
            using (RootIdentityProbeResult result =
                new Win32RootIdentityResolver().Probe(Staged.FullPath))
            {
                if (workResult.State
                        != RootIdentityProbeState.VerifiedExistingDirectory
                    || workResult.Handle is not
                        { Snapshot.AncestryVerified: true } workHandle
                    || result.State
                        != RootIdentityProbeState.VerifiedExistingDirectory
                    || result.Handle is not
                        { Snapshot.AncestryVerified: true } handle)
                    throw new IOException(
                        "The test staged payload identity is unavailable.");
                workIdentity = workHandle.Snapshot.Identity;
                payloadIdentity = handle.Snapshot.Identity;
            }

            return await publish(
                new ComicSourcePublishProof(
                    Staged,
                    requestedIngestOperationId,
                    workIdentity,
                    payloadIdentity),
                cancellationToken);
        }
    }

    private sealed class MismatchedProofCapability(
        StagedComicSource staged) : IComicSourceStagingCapability
    {
        public StagedComicSource Staged { get; } = staged;

        public async Task<TResult> RunVerifiedPublishAsync<TResult>(
            Guid ingestOperationId,
            Func<ComicSourcePublishProof, CancellationToken, Task<TResult>>
                publish,
            CancellationToken cancellationToken)
        {
            string workRoot = Path.GetDirectoryName(Staged.FullPath)
                ?? throw new IOException(
                    "The staged comic operation root is unavailable.");
            RootIdentity workIdentity;
            RootIdentity payloadIdentity;
            using (RootIdentityProbeResult workResult =
                new Win32RootIdentityResolver().Probe(workRoot))
            using (RootIdentityProbeResult result =
                new Win32RootIdentityResolver().Probe(Staged.FullPath))
            {
                if (workResult.State
                        != RootIdentityProbeState.VerifiedExistingDirectory
                    || workResult.Handle is not
                        { Snapshot.AncestryVerified: true } workHandle
                    || result.State
                        != RootIdentityProbeState.VerifiedExistingDirectory
                    || result.Handle is not
                        { Snapshot.AncestryVerified: true } handle)
                    throw new IOException(
                        "The test staged payload identity is unavailable.");
                workIdentity = workHandle.Snapshot.Identity;
                payloadIdentity = handle.Snapshot.Identity;
            }

            return await publish(
                new ComicSourcePublishProof(
                    Staged,
                    Guid.NewGuid(),
                    workIdentity,
                    payloadIdentity),
                cancellationToken);
        }
    }

    private sealed class FixedProofCapability(
        StagedComicSource staged,
        Guid ingestOperationId,
        RootIdentity workRootIdentity,
        RootIdentity payloadIdentity)
        : IComicSourceStagingCapability
    {
        public StagedComicSource Staged { get; } = staged;

        public Task<TResult> RunVerifiedPublishAsync<TResult>(
            Guid requestedIngestOperationId,
            Func<ComicSourcePublishProof, CancellationToken, Task<TResult>>
                publish,
            CancellationToken cancellationToken)
        {
            if (requestedIngestOperationId != ingestOperationId)
                throw new InvalidOperationException(
                    "The fixed proof was requested for another operation.");
            return publish(
                new ComicSourcePublishProof(
                    Staged,
                    ingestOperationId,
                    workRootIdentity,
                    payloadIdentity),
                cancellationToken);
        }
    }

    private sealed class SwapAfterMoveProbe(
        string target,
        string displaced) : IRootIdentityProbe
    {
        private readonly Win32RootIdentityResolver _inner = new();

        public bool Swapped { get; private set; }

        public RootIdentityProbeResult Probe(string path)
        {
            if (!Swapped
                && StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFullPath(path),
                    target))
            {
                Swapped = true;
                Directory.Move(target, displaced);
                Directory.CreateDirectory(target);
                File.WriteAllText(
                    Path.Combine(target, "foreign.txt"),
                    "foreign");
            }

            return _inner.Probe(path);
        }
    }

    private sealed class MutateAfterMoveProbe(
        string target) : IRootIdentityProbe
    {
        private readonly Win32RootIdentityResolver _inner = new();

        public bool Mutated { get; private set; }

        public RootIdentityProbeResult Probe(string path)
        {
            if (!Mutated
                && StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFullPath(path),
                    target))
            {
                Mutated = true;
                File.WriteAllText(
                    Path.Combine(target, "foreign.txt"),
                    "foreign");
            }

            return _inner.Probe(path);
        }
    }

    private sealed class NoOpHasher : IFileHasher
    {
        public Task<string> ComputeSha256Async(
            string path,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                "0000000000000000000000000000000000000000000000000000000000000000");
    }
}
