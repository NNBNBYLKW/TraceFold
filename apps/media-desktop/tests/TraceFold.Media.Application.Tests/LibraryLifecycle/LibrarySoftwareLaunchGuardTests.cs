using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.LibraryLifecycle;

/// <summary>In-memory reader/store policy only. No genuine Host/root/DB/process or SQL race proof.</summary>
public sealed class LibrarySoftwareLaunchGuardTests
{
    [Theory]
    [InlineData(SoftwareLaunchLedgerState.Starting)]
    [InlineData(SoftwareLaunchLedgerState.CreatedSuspended)]
    [InlineData(SoftwareLaunchLedgerState.Running)]
    [InlineData(SoftwareLaunchLedgerState.Unknown)]
    public async Task Same_asset_nonterminal_launch_blocks_a_new_preview_without_calling_commit(SoftwareLaunchLedgerState state)
    {
        var store = new Store();
        var reader = new Reader { Observation = new(true, [Record(store.Id, state)]) };
        var service = new LibraryLifecycleService(store, reader);
        LibraryLifecycleResult result = await service.PreviewAsync(store.Request(), CancellationToken.None);
        Assert.Equal(LibraryLifecycleStatus.Blocked, result.Status);
        Assert.Equal(LibraryLifecycleCode.SoftwareLaunchActive, Assert.Single(result.Issues).Code);
        Assert.Equal(reader.Observation.Records[0].Intent.LaunchId, result.Issues[0].SoftwareLaunchId);
        Assert.Equal(new SoftwareLaunchLedgerActivityQuery(store.Id, store.Id), reader.LastQuery);
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("incomplete")]
    [InlineData("malformed")]
    public async Task Missing_or_untrusted_observation_cannot_become_an_empty_ready_success(string kind)
    {
        var store = new Store();
        var reader = new Reader { Observation = kind == "incomplete" ? new(false, [])
            : new(true, [Record(store.Id, SoftwareLaunchLedgerState.Starting) with { Revision = 9 }]) };
        var service = new LibraryLifecycleService(store, kind == "missing" ? null : reader);
        LibraryLifecycleResult result = await service.PreviewAsync(store.Request(), CancellationToken.None);
        Assert.Equal(LibraryLifecycleStatus.Pending, result.Status);
        Assert.Equal(LibraryLifecycleCode.SoftwareLaunchUnknown, Assert.Single(result.Issues).Code);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task A_launch_added_after_preview_blocks_commit_and_old_versions_do_not_hide_it()
    {
        var store = new Store();
        var reader = new Reader();
        var service = new LibraryLifecycleService(store, reader);
        LibraryLifecyclePreview preview = (await service.PreviewAsync(store.Request(), CancellationToken.None)).Preview!;
        SoftwareLaunchLedgerRecord old = Record(store.Id, SoftwareLaunchLedgerState.Running);
        reader.Observation = new(true, [old with { Intent = old.Intent with { MetadataVersion = 0, LifecycleVersion = 1 } }]);
        LibraryLifecycleResult result = await service.CommitAsync(preview, CancellationToken.None);
        Assert.Equal(LibraryLifecycleStatus.Blocked, result.Status);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task Clear_checks_same_current_scope_and_versions_again_after_the_await()
    {
        var store = new Store();
        var reader = new Reader { OnRead = () => store.Item = store.Item with
            { Binding = store.Item.Binding with { MetadataVersion = 8 } } };
        var service = new LibraryLifecycleService(store, reader);
        LibraryLifecycleResult result = await service.PreviewAsync(store.Request(), CancellationToken.None);
        Assert.Equal(LibraryLifecycleStatus.VersionConflict, result.Status);
        Assert.Equal(0, store.Commits);
        var switched = new Store();
        var switchReader = new Reader { OnRead = () => switched.Scope = NewScope() };
        result = await new LibraryLifecycleService(switched, switchReader).PreviewAsync(switched.Request(), CancellationToken.None);
        Assert.Equal(LibraryLifecycleStatus.Blocked, result.Status);
        Assert.Equal(LibraryLifecycleCode.WrongScope, Assert.Single(result.Issues).Code);
    }

    [Fact]
    public async Task Read_failure_preserves_the_exact_typed_primary_and_never_commits()
    {
        var store = new Store();
        var owner = new UnknownOwner();
        var failure = new SoftwareImportException(SoftwareImportCode.CleanupUnknown, SoftwareImportPhase.ReadOperation,
            SoftwareImportCommitKnowledge.NotAttempted, new InvalidOperationException("db-primary"), retainedResource: owner);
        var reader = new Reader { Failure = failure };
        LibraryLifecycleServiceException error = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() =>
            new LibraryLifecycleService(store, reader).PreviewAsync(store.Request(), CancellationToken.None));
        Assert.Equal(LibraryLifecycleCode.SoftwareLaunchUnknown, error.Code);
        Assert.Same(failure, error.PrimaryFailure);
        Assert.Same(owner, ((SoftwareImportException)error.PrimaryFailure).RetainedResource);
        Assert.Equal(0, owner.Closes); // The reader/DB owner must retain/join it; this policy cannot manufacture closure.
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task Reader_cancellation_is_propagated_and_never_relabelled_as_clear()
    {
        var store = new Store();
        using var cancellation = new CancellationTokenSource();
        var reader = new Reader { OnRead = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new LibraryLifecycleService(store, reader)
            .PreviewAsync(store.Request(), cancellation.Token));
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task Ordinary_media_does_not_read_software_ledger_or_require_a_new_global_producer()
    {
        var store = new Store();
        store.Item = store.Item with { Binding = store.Item.Binding with { StorageRoot = LibraryStorageRoot.Library,
            Content = new(MediaKind.Image, LibraryAssetEntryKind.File, new string('A', 64), 3) } };
        var reader = new Reader { Failure = new InvalidOperationException("must not be called") };
        LibraryLifecycleResult result = await new LibraryLifecycleService(store, reader)
            .PreviewAsync(store.Request(), CancellationToken.None);
        Assert.Equal(LibraryLifecycleStatus.Ready, result.Status);
        Assert.Equal(0, reader.Reads);
    }

    [Fact]
    public async Task Existing_software_capability_rejection_is_not_relaxed_by_a_clear_ledger()
    {
        var store = new Store();
        store.Item = store.Item with { SoftwarePackageSupported = false };
        var reader = new Reader();
        LibraryLifecycleResult result = await new LibraryLifecycleService(store, reader)
            .PreviewAsync(store.Request(), CancellationToken.None);
        Assert.Equal(LibraryLifecycleCode.UnsupportedStorage, Assert.Single(result.Issues).Code);
        Assert.Equal(0, reader.Reads);
    }

    [Fact]
    public async Task Other_asset_does_not_block_and_historical_ack_is_not_a_new_transition()
    {
        var store = new Store();
        var reader = new Reader { Observation = new(true,
            [Record(Guid.Parse("99999999-9999-9999-9999-999999999999"), SoftwareLaunchLedgerState.Starting)]) };
        var service = new LibraryLifecycleService(store, reader);
        LibraryLifecycleRequest request = store.Request();
        LibraryLifecyclePreview preview = (await service.PreviewAsync(request, CancellationToken.None)).Preview!;
        store.Recorded = new(preview, preview.Binding with { LifecycleVersion = preview.Binding.LifecycleVersion + 1 });
        reader.Failure = new InvalidOperationException("old acknowledgement must not become a new operation");
        int reads = reader.Reads;
        Assert.Equal(LibraryLifecycleStatus.Committed, (await service.CommitAsync(preview, CancellationToken.None)).Status);
        Assert.Equal(reads, reader.Reads);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task A_new_launch_after_the_App_check_still_requires_the_final_store_guard()
    {
        var store = new Store();
        var service = new LibraryLifecycleService(store, new Reader());
        LibraryLifecyclePreview preview = (await service.PreviewAsync(store.Request(), CancellationToken.None)).Preview!;
        // This is only a fake final-transaction result; it does not prove SQLite serialization.
        store.FinalResult = new(LibraryLifecycleStatus.Blocked, null,
            [new(LibraryLifecycleCode.SoftwareLaunchActive, SoftwareLaunchId: Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"))]);
        LibraryLifecycleResult result = await service.CommitAsync(preview, CancellationToken.None);
        Assert.Equal(LibraryLifecycleStatus.Blocked, result.Status);
        Assert.Equal(1, store.Commits);
        Assert.Null(result.Operation);
    }

    private static LibraryLifecycleHostScope NewScope() => new(SpaceIdentityState.Assigned,
        new SpaceId(Guid.NewGuid()), Guid.NewGuid()); // Model only, never OS admission.

    private static SoftwareLaunchLedgerRecord Record(Guid assetId, SoftwareLaunchLedgerState state)
    {
        Guid publication = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        string payload = ".tracefold-software-publication-" + publication.ToString("N") + "/payload";
        var intent = new SoftwareLaunchLedgerIntent(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), assetId, assetId,
            Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd"), publication, 0, 7, 3, new string('A', 64), new string('B', 64),
            payload, new string('C', 64), 1, payload + "/app.exe", 3, new string('D', 64));
        return new(intent, state == SoftwareLaunchLedgerState.Starting ? 0 : 1, state,
            new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero), state == SoftwareLaunchLedgerState.Unknown ? "observer_unknown" : null,
            state == SoftwareLaunchLedgerState.CreatedSuspended ? new SoftwareLaunchProcessMetadata(123, 456, "job:fake") : null);
    }

    private sealed class Reader : ISoftwareLaunchLedgerReader
    {
        public SoftwareLaunchLedgerActivityObservation Observation { get; set; } = new(true, []);
        public SoftwareLaunchLedgerActivityQuery? LastQuery { get; private set; }
        public int Reads { get; private set; }
        public Action? OnRead { get; set; }
        public Exception? Failure { get; set; }
        public Task<SoftwareLaunchLedgerRecord?> FindAsync(Guid id, CancellationToken ct) =>
            throw new InvalidOperationException("lifecycle must query exact nonterminal package activity");
        public Task<SoftwareLaunchLedgerActivityObservation> ReadNonterminalAsync(SoftwareLaunchLedgerActivityQuery query, CancellationToken ct)
        {
            Reads++; LastQuery = query; OnRead?.Invoke(); ct.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return Task.FromResult(Observation);
        }
    }

    private sealed class Store : ILibraryLifecycleStore
    {
        public Guid Id { get; } = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        public LibraryLifecycleHostScope Scope { get; set; } = NewScope();
        public LibraryLifecycleSnapshot Item { get; set; }
        public LibraryLifecycleRecordedOperation? Recorded { get; set; }
        public LibraryLifecycleStoreResult? FinalResult { get; set; }
        public int Commits { get; private set; }
        public Store() => Item = new(new(Scope, Id, 7, 3,
            new(MediaKind.Software, LibraryAssetEntryKind.SoftwarePackage, new string('A', 64), 3),
            "PAYLOAD", LibraryStorageRoot.Software), LibraryLifecycleState.Active, LibraryLifecycleAccess.Permitted,
            LibraryLifecycleContentState.Matches, LibraryLifecyclePathState.ReservedForAsset, Id, true, [], true);
        public LibraryLifecycleRequest Request() => new(Scope, Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee"), Id,
            LibraryLifecycleAction.Archive, Item.Binding.MetadataVersion, Item.Binding.LifecycleVersion);
        public Task<LibraryLifecycleHostScope> GetScopeAsync(CancellationToken ct) => Task.FromResult(Scope);
        public Task<LibraryLifecycleSnapshot?> InspectAsync(Guid id, CancellationToken ct) => Task.FromResult<LibraryLifecycleSnapshot?>(Item);
        public Task<LibraryLifecycleRecordedOperation?> FindOperationAsync(Guid id, CancellationToken ct) => Task.FromResult(Recorded);
        public Task<LibraryLifecycleStoreResult> TryCommitAsync(LibraryLifecyclePreview expected, CancellationToken ct)
        { Commits++; return Task.FromResult(FinalResult ?? throw new InvalidOperationException("test must explicitly supply transaction outcome")); }
    }

    private sealed class UnknownOwner : IAsyncDisposable
    {
        public int Closes { get; private set; }
        public ValueTask DisposeAsync() { Closes++; throw new InvalidOperationException("policy cannot close unknown DB resources"); }
    }
}
