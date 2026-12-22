using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.LibraryLifecycle;

/// <summary>Pure early-boundary definitions only. No fixture/native/DB initialization or discovery I/O.</summary>
public sealed class CurrentHostLibraryLifecycleGrantFactoryTests
{
    [Fact]
    public async Task Construction_and_empty_close_do_not_query_sid_roots_settings_or_database()
    {
        var dependencies = new Dependencies();
        var factory = dependencies.Factory();
        await factory.DisposeAsync();
        dependencies.AssertUntouched();
    }

    [Fact]
    public async Task Missing_parent_is_typed_denied_before_any_dependency_io()
    {
        var dependencies = new Dependencies();
        await using var factory = dependencies.Factory();
        var error = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() =>
            factory.AcquireAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(LibraryLifecycleCode.AccessDenied, error.Code);
        Assert.Equal(LibraryLifecycleCommitKnowledge.NotAttempted, error.CommitKnowledge);
        dependencies.AssertUntouched();
    }

    [Fact]
    public async Task Public_lease_interface_is_not_the_coordinators_actual_private_parent()
    {
        var dependencies = new Dependencies();
        await using var factory = dependencies.Factory(new FakeLease());
        var error = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() =>
            factory.AcquireAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(LibraryLifecycleCode.AccessUnknown, error.Code);
        dependencies.AssertUntouched();
    }

    [Fact]
    public async Task Producer_registrations_and_a_scope_dto_cannot_replace_a_real_host_grant()
    {
        var dependencies = new Dependencies();
        var registry = new LibraryLifecycleContentUseRegistry();
        await using var factory = dependencies.Factory(content: registry);
        var registrations = Enum.GetValues<LibraryLifecycleContentProducer>()
            .Select(kind => registry.RegisterProducer(kind, new object())).ToArray();
        var error = Assert.Throws<LibraryLifecycleServiceException>(() =>
            registry.Inspect(new FakeGrant(), Guid.Parse("11111111-1111-4111-8111-111111111111"), "BOOK/FILE.CBZ"));
        Assert.Equal(LibraryLifecycleCode.WrongScope, error.Code);
        foreach (var producer in registrations) await producer.DisposeAsync();
        dependencies.AssertUntouched();
    }

    private sealed class Dependencies
    {
        private readonly NeverContexts _contexts = new();
        private readonly NeverSettings _settings = new();
        private readonly NeverResolver _resolver = new();
        public CurrentHostLibraryLifecycleGrantFactory Factory(IRootClaimLease? managed = null, LibraryLifecycleContentUseRegistry? content = null)
            => new(_contexts, new AppDataPaths(@"T:\unopened", @"T:\unopened\database\space.db", @"T:\unopened\logs", @"T:\unopened\work"),
                _settings, new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\unopened-control", "S-1-5-21-1-2-3-1001"),
                    _resolver, Guid.Parse("22222222-2222-4222-8222-222222222222")), content ?? new(), managed);
        public void AssertUntouched() { Assert.Equal(0, _contexts.Calls); Assert.Equal(0, _settings.Calls); Assert.Equal(0, _resolver.Calls); }
    }
    private sealed class NeverContexts : IDbContextFactory<MediaDesktopDbContext>
    {
        public int Calls { get; private set; }
        public MediaDesktopDbContext CreateDbContext() { Calls++; throw new InvalidOperationException("test.database_not_expected"); }
        public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        { Calls++; throw new InvalidOperationException("test.database_not_expected"); }
    }
    private sealed class NeverSettings : IDirectorySettingsStore
    {
        public int Calls { get; private set; }
        public Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken)
        { Calls++; throw new InvalidOperationException("test.settings_not_expected"); }
        public Task SaveAsync(LibraryFolders folders, CancellationToken cancellationToken)
        { Calls++; throw new InvalidOperationException("test.settings_not_expected"); }
    }
    private sealed class NeverResolver : ISpaceRootIdentityResolver
    {
        public int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath) { Calls++; throw new InvalidOperationException("test.native_not_expected"); }
    }
    private sealed class FakeLease : IRootClaimLease
    {
        public SpaceContext Context => throw new InvalidOperationException("test.dto_not_authority");
        public RootClaimLeaseReference Reference => throw new InvalidOperationException("test.dto_not_authority");
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class FakeGrant : ILibraryLifecycleHostGrant
    {
        public LibraryLifecycleHostScope Scope { get; } = new(SpaceIdentityState.LegacyUnassigned, default,
            Guid.Parse("33333333-3333-4333-8333-333333333333"));
        public RootIdentitySnapshot DataRoot => throw new InvalidOperationException("test.dto_not_authority");
        public RootIdentitySnapshot? LibraryRoot => throw new InvalidOperationException("test.dto_not_authority");
        public string DatabasePath => throw new InvalidOperationException("test.dto_not_authority");
        public void EnsureActive() => throw new InvalidOperationException("test.foreign_grant_should_not_be_called");
        public ValueTask<LibraryLifecycleMutationUseResult> TryAcquireMutationAsync(Guid assetId, string normalizedRelativePath,
            CancellationToken cancellationToken) => throw new InvalidOperationException("test.dto_not_authority");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
