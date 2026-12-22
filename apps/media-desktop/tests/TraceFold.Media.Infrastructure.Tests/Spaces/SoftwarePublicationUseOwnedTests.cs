using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Unexecuted owned definition. Future execution requires explicit permission
/// for fresh workspace-cache SID/Win32/private JSON/SQLite initialization and
/// one owned file. No Host, process, GUI, source move/delete or software execution.
/// Discovery and construction perform no I/O; every fixture leaf is retained.
/// </summary>
[Collection("OwnedRelocationRecoverySerial")]
[Trait("Effects", "OwnedSidWin32JsonSqliteFile_NoProcess_NoHost_NoDelete")]
public sealed class SoftwarePublicationUseOwnedTests
{
    [Fact]
    public async Task Genuine_software_use_creates_only_a_fresh_container_and_holds_parent_until_actual_file_close()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using RecoveryOwnedFixture fixture = RecoveryOwnedFixture.Create();
        using OwnedValidationLaunchEnvironment environment = await fixture.OpenScopeAsync(token);
        var creator = new ManagedSpaceCreationService(environment.Coordinator, environment.IdentityProbe);
        ManagedSpaceCreationResult created = await creator.CreateAsync(new("Software publication owned",
            fixture.Root, "managed-software", ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
        Assert.True(created.Ready);
        SpaceContext context = await environment.Coordinator.ResolveRegisteredReadyAsync(created.SpaceId, token);
        IRootClaimLease parent = await environment.Coordinator.AcquireAsync(new(context,
            RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        AdmittedSoftwarePublicationUse? use = null;
        DelayedOwnedFile? resources = null;
        Exception? primary = null;
        try
        {
            byte[] before = SpaceRegistryFile.ReadFile(fixture.RegistryPath, SpaceRegistryCodec.MaximumByteLength);
            use = environment.Coordinator.RetainSoftwarePublicationUse(parent, token);
            SoftwarePublicationTarget target = use.CreateFreshContainer(token);
            Assert.NotEqual(Guid.Empty, target.PublicationId);
            Assert.Equal(use.PublicationId, target.PublicationId);
            Assert.Equal(context.DataRoot.Identity, use.DataRoot.Identity);
            Assert.Equal(context.SpaceId, use.Session.ManagedSpaceId);
            Assert.Same(target, use.CreateFreshContainer(token));
            Assert.Equal(Path.Combine(use.SoftwareRoot.CanonicalPath,
                ".tracefold-software-publication-" + use.PublicationId.ToString("N")), target.ContainerRoot.CanonicalPath,
                ignoreCase: true);
            Assert.Equal(Path.Combine(target.ContainerRoot.CanonicalPath, "payload"), target.PayloadPath);
            Assert.False(Directory.Exists(target.PayloadPath));
            Assert.Empty(Directory.EnumerateFileSystemEntries(target.ContainerRoot.CanonicalPath));
            Assert.Equal(before, SpaceRegistryFile.ReadFile(fixture.RegistryPath, SpaceRegistryCodec.MaximumByteLength));

            string ownedInput = Path.Combine(fixture.Root, "owned-close-input.bin");
            RecoveryOwnedFixture.WriteNew(ownedInput, new byte[] { 1, 2, 3, 4 });
            resources = new(new FileStream(ownedInput, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous));
            use.AttachOwnedResources(resources, token);
            Task parentClosing = parent.DisposeAsync().AsTask();
            Assert.False(parentClosing.IsCompleted);
            Task closing = use.DisposeAsync().AsTask();
            await resources.Started.Task.WaitAsync(token);
            Assert.False(closing.IsCompleted);
            Assert.False(parentClosing.IsCompleted);
            IOException held = Assert.Throws<IOException>(() =>
            {
                using var competing = new FileStream(Path.Combine(fixture.Namespace,
                    "claim-" + parent.Reference.ClaimId.ToString("N") + ".lease"),
                    FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            });
            Assert.Contains(held.HResult & 0xffff, new[] { 32, 33 });
            resources.AllowClose.TrySetResult();
            await closing.WaitAsync(token);
            await parentClosing.WaitAsync(token);
            Assert.True(resources.SoftwarePublicationCloseConfirmed);
            Assert.True(Directory.Exists(target.ContainerRoot.CanonicalPath));

            await using IRootClaimLease reopened = await environment.Coordinator.AcquireAsync(new(context,
                RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
            Assert.Equal(context.DataRoot.Identity, reopened.Reference.RootIdentity);
            Assert.NotEqual(parent.Reference.ClaimId, reopened.Reference.ClaimId);
        }
        catch (Exception error) { primary = error; }
        resources?.AllowClose.TrySetResult();
        var cleanup = new List<Exception>();
        if (use is not null)
            try { await use.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); }
        if (resources is not null && !resources.SoftwarePublicationCloseConfirmed)
            try { await resources.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); }
        try { await parent.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); }
        if (cleanup.Count != 0) throw new SpacesFailureAggregateException(new SpacesFailureFacts(primary, cleanup,
            SpacesFailurePhase.SessionRelease, "test.software_publication_close_unknown"));
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private sealed class DelayedOwnedFile(FileStream file) : IAsyncDisposable, ISoftwarePublicationCloseAcknowledgement
    {
        private Exception? _unknown;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllowClose { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SoftwarePublicationCloseConfirmed { get; private set; }
        public async ValueTask DisposeAsync()
        {
            if (SoftwarePublicationCloseConfirmed) return;
            if (_unknown is not null) throw new SpaceClaimException("test.owned_file_close_unknown", _unknown);
            Started.TrySetResult();
            await AllowClose.Task; // Cleanup is joined, never abandoned on a test timeout.
            try { await file.DisposeAsync(); SoftwarePublicationCloseConfirmed = true; }
            catch (Exception error) { _unknown = error; throw; }
        }
    }
}
