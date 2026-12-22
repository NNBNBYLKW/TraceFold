using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Interop;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Unexecuted owned Native/JSON/managed SQLite-setup definition, not an actual Host/search/pipe scenario.</summary>
[Collection("OwnedRelocationRecoverySerial")]
[Trait("Effects", "OwnedSidWin32JsonSqliteSetup_NoHost_NoPipe_NoProcess_NoDelete")]
public sealed class InteropReadHostUseOwnedTests
{
    [Fact]
    public async Task Genuine_read_use_binds_the_existing_database_and_defers_parent_close_until_confirmed()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using RecoveryOwnedFixture fixture = RecoveryOwnedFixture.Create();
        using OwnedValidationLaunchEnvironment environment = await fixture.OpenScopeAsync(token);
        var creator = new ManagedSpaceCreationService(environment.Coordinator, environment.IdentityProbe);
        ManagedSpaceCreationResult created = await creator.CreateAsync(new("Interop read use owned",
            fixture.Root, "managed-read", ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
        SpaceContext context = await environment.Coordinator.ResolveRegisteredReadyAsync(created.SpaceId, token);
        IRootClaimLease parent = await environment.Coordinator.AcquireAsync(new(context,
            RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        IInteropReadHostUse? use = null;
        Exception? primary = null;
        try
        {
            var factory = new CurrentHostInteropReadUseFactory(environment.Coordinator, parent, created.Paths);
            byte[] before = SpaceRegistryFile.ReadFile(fixture.RegistryPath, SpaceRegistryCodec.MaximumByteLength);
            use = await factory.AcquireAsync(token);
            InteropReadHostBinding original = use.Binding;
            Assert.Equal(context.SpaceId, original.SpaceId);
            Assert.Equal(context.DataRoot.Identity, original.DataRootIdentity);
            Assert.Equal(context.DescriptorSha256, original.DescriptorSha256);
            Assert.NotNull(original.DatabaseIdentity);
            use.EnsureActive();
            Assert.Equal(before, SpaceRegistryFile.ReadFile(fixture.RegistryPath, SpaceRegistryCodec.MaximumByteLength));
            Task closing = parent.DisposeAsync().AsTask();
            Assert.False(closing.IsCompleted);
            InteropReadHostUseException sealedEntry = await Assert.ThrowsAsync<InteropReadHostUseException>(() => factory.AcquireAsync(token).AsTask());
            Assert.Equal(InteropReadHostUseCode.Unavailable, sealedEntry.Code);
            use.EnsureActive(); // An already-retained search may finish while new admission is sealed.
            await use.DisposeAsync();
            Assert.True(use.CloseConfirmed);
            await closing.WaitAsync(token);
            await using IRootClaimLease nextParent = await environment.Coordinator.AcquireAsync(new(context,
                RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
            var nextFactory = new CurrentHostInteropReadUseFactory(environment.Coordinator, nextParent, created.Paths);
            await using IInteropReadHostUse nextUse = await nextFactory.AcquireAsync(token);
            Assert.NotEqual(original.Session, nextUse.Binding.Session);
            Assert.Equal(original.DatabaseIdentity, nextUse.Binding.DatabaseIdentity);
        }
        catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        if (use is not null) try { await use.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); }
        try { await parent.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); }
        if (cleanup.Count != 0) throw new InteropReadHostUseException(InteropReadHostUseCode.CloseUnknown,
            primary ?? cleanup[0], cleanup);
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        Assert.True(Directory.Exists(fixture.Root)); // All fixture leaves stay, including on failure.
    }
}
