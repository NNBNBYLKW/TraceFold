using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Interop;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Interop;

internal sealed class ReadOnlyIpcTestHarness : IAsyncDisposable
{
    private readonly MutableTimeProvider _clock;

    private ReadOnlyIpcTestHarness(
        ReadOnlyIpcAccessService service,
        FakeSearchService search,
        FakeRecentSoftwareImportService? recentImports,
        FakeProcessingHistoryService? processingHistory,
        FakeListenerFactory listeners,
        FakeInteropReadHostUseFactory hostUses,
        FakeRootClaimLease? lease,
        ReadOnlyIpcHostTarget target,
        MutableTimeProvider clock)
    {
        Service = service;
        Search = search;
        RecentImports = recentImports;
        ProcessingHistory = processingHistory;
        Listeners = listeners;
        HostUses = hostUses;
        Lease = lease;
        Target = target;
        _clock = clock;
    }

    public ReadOnlyIpcAccessService Service { get; }
    public FakeSearchService Search { get; }
    public FakeRecentSoftwareImportService? RecentImports { get; }
    public FakeProcessingHistoryService? ProcessingHistory { get; }
    public FakeListenerFactory Listeners { get; }
    public FakeInteropReadHostUseFactory HostUses { get; }
    public FakeRootClaimLease? Lease { get; }
    public ReadOnlyIpcHostTarget Target { get; }
    public TimeProvider Clock => _clock;

    public static ReadOnlyIpcTestHarness Managed(
        FakeSearchService? search = null,
        bool markReady = true,
        FakeRecentSoftwareImportService? recentImports = null,
        FakeProcessingHistoryService? processingHistory = null)
    {
        var clock = new MutableTimeProvider(
            new DateTimeOffset(2026, 10, 30, 13, 0, 0, TimeSpan.Zero));
        SpaceContext context = CreateContext();
        var lease = new FakeRootClaimLease(context);
        var target = new ReadOnlyIpcHostTarget(
            lease,
            "4.0.0-readonlyipc.test",
            new ReadOnlyIpcHostIdentity(
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Guid.Parse("22222222-2222-2222-2222-222222222222"),
                clock.GetUtcNow()));
        var listeners = new FakeListenerFactory();
        var resolvedSearch = search ?? new FakeSearchService();
        var hostUses = new FakeInteropReadHostUseFactory(
            CreateBinding(context));
        var service = new ReadOnlyIpcAccessService(
            target,
            resolvedSearch,
            listeners,
            new Lazy<IInteropReadHostUseFactory>(() => hostUses),
            clock,
            recentImports,
            processingHistory);
        if (markReady) service.MarkHostReady();
        return new(
            service,
            resolvedSearch,
            recentImports,
            processingHistory,
            listeners,
            hostUses,
            lease,
            target,
            clock);
    }

    public static ReadOnlyIpcTestHarness Legacy()
    {
        var clock = new MutableTimeProvider(
            new DateTimeOffset(2026, 10, 30, 13, 0, 0, TimeSpan.Zero));
        var target = new ReadOnlyIpcHostTarget(
            null,
            "4.0.0-readonlyipc.test",
            new ReadOnlyIpcHostIdentity(
                Guid.Parse("33333333-3333-3333-3333-333333333333"),
                Guid.Parse("44444444-4444-4444-4444-444444444444"),
                clock.GetUtcNow()));
        var listeners = new FakeListenerFactory();
        var search = new FakeSearchService();
        var hostUses = new FakeInteropReadHostUseFactory(
            CreateBinding(CreateContext()));
        var service = new ReadOnlyIpcAccessService(
            target,
            search,
            listeners,
            new Lazy<IInteropReadHostUseFactory>(() => hostUses),
            clock);
        service.MarkHostReady();
        return new(
            service,
            search,
            null,
            null,
            listeners,
            hostUses,
            null,
            target,
            clock);
    }

    public async Task<ReadOnlyIpcEnableResult> EnableAsync()
    {
        ReadOnlyIpcEnableResult result =
            await Service.EnableAsync(CancellationToken.None);
        if (!result.Succeeded)
            throw new InvalidOperationException(result.ErrorCode);
        return result;
    }

    public string ConnectionToken()
    {
        Assert.True(Service.TryCreateConnectionInfoText(out string text));
        using var document = System.Text.Json.JsonDocument.Parse(text);
        return document.RootElement.GetProperty("token").GetString()!;
    }

    public InteropRequest ContextRequest(string token) => new()
    {
        Version = InteropProtocol.Version,
        RequestId = Guid.NewGuid(),
        Method = InteropProtocol.ContextGet,
        InstanceId = Target.Identity.InstanceId,
        SessionId = Target.Identity.SessionId,
        SpaceId = Target.Space!.SpaceId.Value,
        Token = token
    };

    public InteropRequest SearchRequest(string token, int limit = 20) => new()
    {
        Version = InteropProtocol.Version,
        RequestId = Guid.NewGuid(),
        Method = InteropProtocol.SearchQuery,
        InstanceId = Target.Identity.InstanceId,
        SessionId = Target.Identity.SessionId,
        SpaceId = Target.Space!.SpaceId.Value,
        Token = token,
        Query = "manual",
        Limit = limit
    };

    public InteropRequest SoftwareImportsRequest(
        string token,
        int limit = 20) => new()
    {
        Version = InteropProtocol.Version,
        RequestId = Guid.NewGuid(),
        Method = InteropProtocol.SoftwareImportsRecent,
        InstanceId = Target.Identity.InstanceId,
        SessionId = Target.Identity.SessionId,
        SpaceId = Target.Space!.SpaceId.Value,
        Token = token,
        Limit = limit
    };

    public InteropRequest ProcessingJobRequest(
        string token,
        Guid jobId) => new()
    {
        Version = InteropProtocol.Version,
        RequestId = Guid.NewGuid(),
        Method = InteropProtocol.ProcessingJobGet,
        InstanceId = Target.Identity.InstanceId,
        SessionId = Target.Identity.SessionId,
        SpaceId = Target.Space!.SpaceId.Value,
        Token = token,
        JobId = jobId
    };

    public Task<InteropResponse> InvokeAsync(InteropRequest request) =>
        (Listeners.Listener
            ?? throw new InvalidOperationException("listener_not_created"))
        .InvokeAsync(request);

    public void Advance(TimeSpan duration) => _clock.Advance(duration);

    public async ValueTask DisposeAsync()
    {
        await Service.DisposeAsync();
        Lease?.Dispose();
    }

    private static SpaceContext CreateContext()
    {
        var spaceId = new SpaceId(
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
        var identity = new RootIdentity(
            0x123456789ABCDEF0,
            "0123456789ABCDEF0123456789ABCDEF");
        var parent = new RootIdentity(
            0x123456789ABCDEF0,
            "FEDCBA9876543210FEDCBA9876543210");
        return new(
            new SpaceDescriptor(spaceId, "Interop test"),
            new RootIdentitySnapshot(
                identity,
                Path.Combine(
                    Path.GetTempPath(),
                    "tracefold-interop-test-space"),
                [parent],
                ancestryVerified: true),
            new string('A', 64));
    }

    private static InteropReadHostBinding CreateBinding(
        SpaceContext context) =>
        new(
            context.SpaceId,
            WriterSessionReference.ForManaged(
                context.SpaceId,
                Guid.Parse("77777777-7777-7777-7777-777777777777"),
                Guid.Parse("88888888-8888-8888-8888-888888888888")),
            context.DataRoot.Identity,
            context.DescriptorSha256,
            new RootIdentity(
                0x123456789ABCDEF0,
                "11111111111111111111111111111111"),
            Path.Combine(
                context.DataRoot.CanonicalPath,
                SpaceDescriptorContract.DatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)));
}

internal sealed class FakeSearchService : IUnifiedSearchService
{
    public UnifiedSearchResult Result { get; set; } =
        ReadOnlyIpcTestHarnessResults.Success();

    public Action? OnSubmit { get; set; }
    public int Calls { get; private set; }

    public Task<UnifiedSearchResult> SubmitAsync(
        string? text,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        OnSubmit?.Invoke();
        return Task.FromResult(Result with { QueryText = text?.Trim() ?? string.Empty });
    }
}

internal sealed class FakeRecentSoftwareImportService
    : IRecentSoftwareImportService
{
    public RecentSoftwareImportSnapshot Snapshot { get; set; } =
        new([], false);
    public Func<CancellationToken, Task<RecentSoftwareImportSnapshot>>?
        OnRead { get; set; }
    public int Calls { get; private set; }
    public CancellationToken LastToken { get; private set; }

    public async Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        LastToken = cancellationToken;
        return OnRead is null
            ? Snapshot
            : await OnRead(cancellationToken);
    }

    public Task<bool> ValidateLibraryNavigationAsync(
        Guid importOperationId,
        Guid assetId,
        CancellationToken cancellationToken)
    {
        _ = importOperationId;
        _ = assetId;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }
}

internal sealed class FakeProcessingHistoryService
    : IPreprocessingHistoryService
{
    public string ServiceBinding { get; } = "processing-history-fixture";
    public PreprocessingHistoryRow? Row { get; set; }
    public int Calls { get; private set; }
    public Guid? RequestedJobId { get; private set; }

    public Task<PreprocessingHistoryRow?> FindByJobIdAsync(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        RequestedJobId = jobId;
        return Task.FromResult(Row);
    }

    public Task<PreprocessingHistoryPage> ReadPageAsync(
        PreprocessingHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        _ = request;
        _ = cancellationToken;
        throw new NotSupportedException();
    }

    public Task<PreprocessingHistoryInboxItemHistory>
        FindByInboxItemIdAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
    {
        _ = inboxItemId;
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException();
    }

    public bool TrySealForShutdown() => true;

    public ValueTask<PreprocessingHistoryCloseObservation>
        CloseForShutdownAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return ValueTask.FromResult(
            new PreprocessingHistoryCloseObservation(
                true,
                PreprocessingHistoryCloseCode.Confirmed,
                []));
    }
}

internal static class ReadOnlyIpcTestHarnessResults
{
    public static UnifiedSearchResult Success()
    {
        var libraryIds = new[]
        {
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Guid.Parse("10000000-0000-0000-0000-000000000002")
        };
        var groups = Enum.GetValues<UnifiedSearchGroupKind>()
            .Select(kind => kind switch
            {
                UnifiedSearchGroupKind.Library => new UnifiedSearchGroupResult(
                    kind,
                    UnifiedSearchGroupStatus.Succeeded,
                    libraryIds.Select((id, index) =>
                        new UnifiedSearchItem(
                            kind,
                            id,
                            $"Manual {index}",
                            MetadataVersion: 3,
                            MediaKind:
                                TraceFold.Media.Application.Intake.MediaKind.Comic))
                        .ToArray(),
                    HasMore: true,
                    ErrorCode: null),
                UnifiedSearchGroupKind.Inbox => new UnifiedSearchGroupResult(
                    kind,
                    UnifiedSearchGroupStatus.Failed,
                    [],
                    HasMore: null,
                    ErrorCode: UnifiedSearchErrorCode.InboxFailed),
                _ => new UnifiedSearchGroupResult(
                    kind,
                    UnifiedSearchGroupStatus.Succeeded,
                    [],
                    HasMore: false,
                    ErrorCode: null)
            }).ToArray();
        return new(
            "manual",
            UnifiedSearchStatus.PartiallyFailed,
            groups,
            ErrorCode: null);
    }
}

internal sealed class FakeInteropReadHostUseFactory(
    InteropReadHostBinding binding) : IInteropReadHostUseFactory
{
    public InteropReadHostBinding Binding { get; } = binding;
    public InteropReadHostBinding? NextBindingOverride { get; set; }
    public int AcquireFailuresRemaining { get; set; }
    public int CloseFailuresRemaining { get; set; }
    public bool ResolveFailedCloseOnRetry { get; set; }
    public int CreatedCount { get; private set; }
    public int ClosedCount { get; private set; }
    public FakeInteropReadHostUse? LastUse { get; private set; }

    public ValueTask<IInteropReadHostUse> AcquireAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (AcquireFailuresRemaining > 0)
        {
            AcquireFailuresRemaining--;
            throw new InteropReadHostUseException(
                InteropReadHostUseCode.Unavailable,
                new InvalidOperationException("fixture acquire failure"));
        }

        InteropReadHostBinding selected =
            NextBindingOverride ?? Binding;
        NextBindingOverride = null;
        var use = new FakeInteropReadHostUse(this, selected);
        CreatedCount++;
        LastUse = use;
        return new(use);
    }

    internal void Closed() => ClosedCount++;
}

internal sealed class FakeInteropReadHostUse(
    FakeInteropReadHostUseFactory owner,
    InteropReadHostBinding binding) : IInteropReadHostUse
{
    private bool _closed;
    private bool _failed;
    private InteropReadHostUseException? _closeFailure;

    public InteropReadHostBinding Binding { get; } = binding;
    public bool CloseConfirmed => _closed;
    public int CloseAttempts { get; private set; }

    public void EnsureActive()
    {
        if (_closed || _failed)
        {
            throw new InteropReadHostUseException(
                InteropReadHostUseCode.Closed,
                new InvalidOperationException("fixture use closed"));
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_closed) return ValueTask.CompletedTask;
        CloseAttempts++;
        if (_closeFailure is not null)
        {
            if (!owner.ResolveFailedCloseOnRetry)
                throw _closeFailure;
            _closeFailure = null;
            _failed = false;
        }
        if (owner.CloseFailuresRemaining > 0)
        {
            owner.CloseFailuresRemaining--;
            _failed = true;
            _closeFailure = new InteropReadHostUseException(
                InteropReadHostUseCode.CloseUnknown,
                new IOException("fixture host-use close failure"));
            throw _closeFailure;
        }

        _closed = true;
        owner.Closed();
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeListenerFactory : IReadOnlyIpcListenerFactory
{
    public FakeListener? Listener { get; private set; }

    public IReadOnlyIpcListener Create(string endpoint)
    {
        Listener = new(endpoint);
        return Listener;
    }
}

internal sealed class FakeListener(string endpoint) : IReadOnlyIpcListener
{
    private ReadOnlyIpcConnectionHandler? _handler;

    public string Endpoint { get; } = endpoint;
    public int StartCount { get; private set; }
    public int StopCount { get; private set; }
    public int StopFailuresRemaining { get; set; }
    public TaskCompletionSource? StopGate { get; set; }

    public Task StartAsync(
        ReadOnlyIpcConnectionHandler handler,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StartCount++;
        _handler = handler;
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StopCount++;
        if (StopFailuresRemaining > 0)
        {
            StopFailuresRemaining--;
            throw new IOException("fixture listener close failure");
        }
        if (StopGate is not null)
            await StopGate.Task.WaitAsync(cancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public async Task<InteropResponse> InvokeAsync(InteropRequest request)
    {
        ReadOnlyIpcConnectionHandler handler = _handler
            ?? throw new InvalidOperationException("listener_not_started");
        await using var stream = new MemoryStream();
        await InteropWireCodec.WriteRequestAsync(
            stream,
            request,
            CancellationToken.None);
        long requestLength = stream.Position;
        stream.Position = 0;
        await handler(stream, CancellationToken.None);
        stream.Position = requestLength;
        return await InteropWireCodec.ReadResponseAsync(
            stream,
            CancellationToken.None);
    }
}

internal sealed class FakeRootClaimLease(SpaceContext context)
    : IRootClaimLease, IManagedSpaceOperations
{
    public SpaceContext Context { get; } = context;
    public RootClaimLeaseReference Reference { get; } = new(
        Guid.Parse("55555555-5555-5555-5555-555555555555"),
        Guid.Parse("66666666-6666-6666-6666-666666666666"),
        context.SpaceId,
        context.DataRoot.Identity);

    public void Dispose()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
        ManagedWorkRootPurpose purpose,
        CancellationToken cancellationToken) =>
        ValueTask.FromException<IManagedSpaceOperation>(
            new NotSupportedException(purpose.ToString()));

    public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(
        string existingDestinationParent,
        CancellationToken cancellationToken) =>
        ValueTask.FromException<IManagedSpaceOperation>(
            new NotSupportedException(existingDestinationParent));
}

internal sealed class MutableTimeProvider(DateTimeOffset current) : TimeProvider
{
    private DateTimeOffset _current = current;

    public override DateTimeOffset GetUtcNow() => _current;

    public void Advance(TimeSpan duration) => _current += duration;
}
