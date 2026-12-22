using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class ManagedSpaceLaunchSessionTests
{
    private static readonly SpaceId FirstSpace =
        SpaceId.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly SpaceId SecondSpace =
        SpaceId.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    [Fact]
    public async Task Resolve_precedes_acquire_and_session_owns_the_lease()
    {
        var events = new List<string>();
        SpaceContext context = Context(FirstSpace, 'A');
        var lease = new RecordingLease(context);
        var coordinator = new RecordingCoordinator(
            context,
            events,
            lease);

        DesktopLaunchOptions options =
            DesktopLaunchOptions.Managed(FirstSpace);
        SpaceContext resolved = await ManagedSpaceLaunchResolver.ResolveAsync(
            options,
            (spaceId, _) =>
            {
                Assert.Equal(FirstSpace, spaceId);
                events.Add("resolve");
                return ValueTask.FromResult(context);
            },
            TestContext.Current.CancellationToken);
        await using ManagedSpaceLaunchSession session =
            await ManagedSpaceLaunchSession.AcquireResolvedPrimaryAsync(
                options,
                resolved,
                coordinator,
                TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "resolve", "acquire" }, events);
        Assert.Same(lease, session.Lease);
        Assert.Same(context, session.Context);
        Assert.Equal(context.DataRoot.CanonicalPath, session.Paths.RootDirectory);

        await session.DisposeAsync();

        Assert.Equal(1, lease.DisposeCalls);
    }

    [Fact]
    public async Task Ready_opener_interface_uses_the_same_primary_order()
    {
        var events = new List<string>();
        SpaceContext context = Context(FirstSpace, 'A');
        var lease = new RecordingLease(context);
        var coordinator = new RecordingCoordinator(
            context,
            events,
            lease);
        var opener = new RecordingOpener(context, events);

        DesktopLaunchOptions options =
            DesktopLaunchOptions.Managed(FirstSpace);
        SpaceContext resolved = await ManagedSpaceLaunchResolver.ResolveAsync(
            options,
            opener,
            TestContext.Current.CancellationToken);
        await using ManagedSpaceLaunchSession session =
            await ManagedSpaceLaunchSession.AcquireResolvedPrimaryAsync(
                options,
                resolved,
                coordinator,
                TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "resolve", "acquire" }, events);
        Assert.Equal(1, opener.Calls);
        Assert.Same(lease, session.Lease);
    }

    [Fact]
    public async Task Ready_resolution_is_separate_from_primary_acquisition()
    {
        var events = new List<string>();
        SpaceContext context = Context(FirstSpace, 'A');
        var lease = new RecordingLease(context);
        var opener = new RecordingOpener(context, events);
        var coordinator = new RecordingCoordinator(
            context,
            events,
            lease);

        SpaceContext resolved = await ManagedSpaceLaunchResolver.ResolveAsync(
            DesktopLaunchOptions.Managed(FirstSpace),
            opener,
            TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "resolve" }, events);
        Assert.Equal(0, coordinator.AcquireCalls);

        await using ManagedSpaceLaunchSession session =
            await ManagedSpaceLaunchSession.AcquireResolvedPrimaryAsync(
                DesktopLaunchOptions.Managed(FirstSpace),
                resolved,
                coordinator,
                TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "resolve", "acquire" }, events);
        Assert.Equal(1, opener.Calls);
        Assert.Same(lease, session.Lease);
    }

    [Fact]
    public async Task Resolver_mismatch_stops_before_acquire()
    {
        var events = new List<string>();
        var lease = new RecordingLease(Context(FirstSpace, 'A'));
        var coordinator = new RecordingCoordinator(
            Context(FirstSpace, 'A'),
            events,
            lease);

        ManagedSpaceLaunchPreparationException error =
            await Assert.ThrowsAsync<ManagedSpaceLaunchPreparationException>(
                async () => await ManagedSpaceLaunchResolver.ResolveAsync(
                    DesktopLaunchOptions.Managed(FirstSpace),
                    (_, _) =>
                    {
                        events.Add("resolve");
                        return ValueTask.FromResult(Context(SecondSpace, 'B'));
                    },
                    TestContext.Current.CancellationToken));

        Assert.Equal("w1.resolver_context_mismatch", error.ErrorCode);
        Assert.Equal(new[] { "resolve" }, events);
        Assert.Equal(0, coordinator.AcquireCalls);
    }

    [Fact]
    public async Task Detach_transfers_the_exact_lease_from_session_disposal()
    {
        var lease = new RecordingLease(Context(FirstSpace, 'A'));
        var coordinator = new RecordingCoordinator(
            lease.Context,
            [],
            lease);
        ManagedSpaceLaunchSession session =
            await ManagedSpaceLaunchSession.AcquireResolvedPrimaryAsync(
                DesktopLaunchOptions.Managed(FirstSpace),
                lease.Context,
                coordinator,
                TestContext.Current.CancellationToken);

        IRootClaimLease detached = session.DetachLease(lease);
        await session.DisposeAsync();

        Assert.Same(lease, detached);
        Assert.Equal(0, lease.DisposeCalls);
    }

    [Fact]
    public async Task Detach_rejects_a_different_or_repeated_lease()
    {
        var lease = new RecordingLease(Context(FirstSpace, 'A'));
        var coordinator = new RecordingCoordinator(
            lease.Context,
            [],
            lease);
        ManagedSpaceLaunchSession session =
            await ManagedSpaceLaunchSession.AcquireResolvedPrimaryAsync(
                DesktopLaunchOptions.Managed(FirstSpace),
                lease.Context,
                coordinator,
                TestContext.Current.CancellationToken);

        Assert.Throws<InvalidOperationException>(
            () => session.DetachLease(
                new RecordingLease(Context(FirstSpace, 'A'))));
        Assert.Same(lease, session.DetachLease(lease));
        Assert.Throws<InvalidOperationException>(
            () => session.DetachLease(lease));
        await session.DisposeAsync();

        Assert.Equal(0, lease.DisposeCalls);
    }

    [Fact]
    public async Task Acquired_same_id_clone_releases_the_lease_before_failure()
    {
        SpaceContext resolved = Context(FirstSpace, 'A');
        SpaceContext clone = Context(
            FirstSpace,
            'B',
            rootSuffix: "-clone",
            identitySuffix: "4");
        var lease = new RecordingLease(clone);
        var coordinator = new RecordingCoordinator(
            clone,
            [],
            lease);

        DesktopLaunchOptions options =
            DesktopLaunchOptions.Managed(FirstSpace);
        SpaceContext acquiredResolution =
            await ManagedSpaceLaunchResolver.ResolveAsync(
                options,
                (_, _) => ValueTask.FromResult(resolved),
                TestContext.Current.CancellationToken);
        ManagedSpaceLaunchPreparationException error =
            await Assert.ThrowsAsync<ManagedSpaceLaunchPreparationException>(
                async () => await ManagedSpaceLaunchSession
                    .AcquireResolvedPrimaryAsync(
                        options,
                        acquiredResolution,
                        coordinator,
                        TestContext.Current.CancellationToken));

        Assert.Equal("w1.acquired_context_mismatch", error.ErrorCode);
        Assert.Equal(1, coordinator.AcquireCalls);
        Assert.Equal(1, lease.DisposeCalls);
    }

    [Fact]
    public async Task Legacy_options_never_resolve_or_acquire()
    {
        var events = new List<string>();
        var coordinator = new RecordingCoordinator(
            Context(FirstSpace, 'A'),
            events,
            new RecordingLease(Context(FirstSpace, 'A')));

        ManagedSpaceLaunchPreparationException error =
            await Assert.ThrowsAsync<ManagedSpaceLaunchPreparationException>(
                async () => await ManagedSpaceLaunchResolver.ResolveAsync(
                    DesktopLaunchOptions.Legacy,
                    (_, _) =>
                    {
                        events.Add("resolve");
                        return ValueTask.FromResult(Context(FirstSpace, 'A'));
                    },
                    TestContext.Current.CancellationToken));

        Assert.Equal("w1.managed_space_required", error.ErrorCode);
        Assert.Empty(events);
        Assert.Equal(0, coordinator.AcquireCalls);
    }

    private static SpaceContext Context(
        SpaceId spaceId,
        char hashCharacter,
        string rootSuffix = "",
        string? identitySuffix = null)
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-managed-session",
            spaceId + rootSuffix);
        string identitySuffixText = identitySuffix
            ?? (spaceId == FirstSpace ? "2" : "3");
        return new SpaceContext(
            new SpaceDescriptor(spaceId, "Managed session"),
            new RootIdentitySnapshot(
                new RootIdentity(
                    1,
                    new string('1', 31)
                    + identitySuffixText),
                root,
                [],
                ancestryVerified: true),
            new string(hashCharacter, 64));
    }

    private sealed class RecordingCoordinator(
        SpaceContext context,
        List<string> events,
        IRootClaimLease lease) : IRootClaimCoordinator
    {
        public int AcquireCalls { get; private set; }

        public ValueTask<IRootClaimLease> AcquireAsync(
            RootClaimRequest request,
            CancellationToken cancellationToken)
        {
            AcquireCalls++;
            events.Add("acquire");
            Assert.Equal(
                RootClaimOperation.OpenExistingSpace,
                request.Operation);
            Assert.Equal(
                RootWriterBoundary.CooperatingManagedWritersOnly,
                request.WriterBoundary);
            Assert.Empty(request.WriteRoots);
            Assert.Equal(context.SpaceId, request.Context.SpaceId);
            return ValueTask.FromResult(lease);
        }
    }

    private sealed class RecordingOpener(
        SpaceContext context,
        List<string> events) : IManagedSpaceOpener
    {
        public int Calls { get; private set; }

        public ValueTask<SpaceContext> ResolveRegisteredReadyAsync(
            SpaceId spaceId,
            CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(FirstSpace, spaceId);
            events.Add("resolve");
            return ValueTask.FromResult(context);
        }
    }

    private sealed class RecordingLease(SpaceContext context) : IRootClaimLease
    {
        public int DisposeCalls { get; private set; }

        public SpaceContext Context { get; } = context;

        public RootClaimLeaseReference Reference { get; } = new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            context.SpaceId,
            context.DataRoot.Identity);

        public void Dispose() => DisposeCalls++;

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }
}
