using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

/// <summary>Definitions only: owned Win32 directory identities/mkdir; supplied operation is not private-session/DB proof.</summary>
[Trait("Effects", "OwnedComicNativePreCopyFailure")]
public sealed class ComicDirectoryPreCopyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registration_failure_never_copies_and_preserves_unknown_ack_and_original_facts(bool releaseFails)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("fixture.windows_identity_required");
        var token = TestContext.Current.CancellationToken;
        string root = ComicFixtures.DirectoryPath();
        string original = Directory.CreateDirectory(Path.Combine(root, "original")).FullName;
        Directory.CreateDirectory(Path.Combine(original, "empty"));
        byte[] png = ComicFixtures.Png();
        await using (var output = new FileStream(Path.Combine(original, "1.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await output.WriteAsync(png, token);
        var reader = new DirectoryComicSourceReader();
        ComicSourceManifest manifest = await reader.IndexOriginalAsync(original, null, token);
        Guid id = Guid.NewGuid();
        string operationRoot = Directory.CreateDirectory(Path.Combine(root, ".tracefold-work-" + id.ToString("N"))).FullName;
        RootIdentitySnapshot identity;
        using (IRootIdentityHandle handle = new Win32RootIdentityResolver().Resolve(operationRoot)) identity = handle.Snapshot;
        var releaseFailure = new IOException("fixture.release_unknown");
        var use = new Use(id, identity, releaseFails ? releaseFailure : null);
        bool copyPhaseReached = false;
        var stager = ComicDirectoryStager.ForManaged(new Operations(use), reader,
            faultForFixture: phase => { if (phase == ComicDirectoryStagePhase.CopyFiles) copyPhaseReached = true; });
        var primary = new IOException("fixture.assignment_ack_unknown");
        primary.Data["fixture.possible_commit"] = true;
        ComicSourcePreCopyRegistration? observed = null;

        ComicDirectoryStagingException failure = await Assert.ThrowsAsync<ComicDirectoryStagingException>(() =>
            stager.StageAsync(new(ComicSourceKind.ImageDirectory, original), manifest, (registration, _) =>
            {
                observed = registration;
                Assert.Equal(id, registration.StageOperationId);
                Assert.Equal(identity.Identity, registration.StageRootIdentity);
                Assert.Same(manifest, registration.Manifest);
                Assert.Empty(Directory.EnumerateFileSystemEntries(registration.PayloadPath));
                using IRootIdentityHandle payload = new Win32RootIdentityResolver().Resolve(registration.PayloadPath);
                Assert.Equal(payload.Snapshot.Identity, registration.PayloadIdentity);
                return Task.FromException(primary);
            }, token));

        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ComicDirectoryStagePhase.RegisterBeforeCopy, failure.Phase);
        Assert.Same(observed, failure.PreCopyRegistration);
        Assert.NotNull(failure.PreCopyRegistration);
        Assert.Null(failure.RegistrationCallbackCompleted); // Never rewrite a possibly committed assignment as false.
        Assert.False(copyPhaseReached);
        Assert.True(failure.ChildrenCleaned);
        Assert.Equal(1, use.DisposeCalls);
        Assert.True(Directory.Exists(operationRoot));
        Assert.False(Directory.Exists(failure.PayloadRoot));
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(original, "1.png"), token));
        if (releaseFails)
        {
            Assert.Null(failure.OperationReleased);
            Assert.Same(releaseFailure, Assert.Single(failure.CleanupFailures));
            Assert.Same(use, failure.RetainedOperationUse);
        }
        else
        {
            Assert.True(failure.OperationReleased);
            Assert.Empty(failure.CleanupFailures);
        }
    }

    private sealed class Use(Guid id, RootIdentitySnapshot root, Exception? releaseFailure) : IManagedSpaceOperation
    {
        public Guid OperationId => id;
        public ManagedWorkRootPurpose Purpose => ManagedWorkRootPurpose.TemporaryWork;
        public RootIdentitySnapshot Root => DisposeCalls == 0 ? root : throw new ObjectDisposedException(nameof(Use));
        public int DisposeCalls { get; private set; }
        public void Dispose() { DisposeCalls++; if (releaseFailure is not null) throw releaseFailure; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
    private sealed class Operations(Use use) : IManagedSpaceOperations
    {
        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(ManagedWorkRootPurpose purpose, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IManagedSpaceOperation>(use);
        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("fixture.unexpected_backup");
    }
}
