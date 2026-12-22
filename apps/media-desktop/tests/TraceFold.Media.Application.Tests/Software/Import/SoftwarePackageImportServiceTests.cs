using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Import;

/// <summary>Fake ports and pure manifests only; no file, DB, root admission, move or executable is used.</summary>
public sealed class SoftwarePackageImportServiceTests
{
    [Fact]
    public async Task Prepared_association_copy_target_move_verify_commit_close_are_ordered_and_actual_id_replays()
    {
        var fixture = new Fixture();
        await using var service = fixture.Service();
        Assert.Empty(fixture.Events); // Constructor never reads fake lease getters or calls a port.
        SoftwareImportReceipt result = await service.ImportAsync(fixture.Request, CancellationToken.None);
        Assert.Equal(fixture.Store.ActualPackageId, result.PackageId);
        Assert.NotEqual(result.PackageId, result.Staging!.OperationId);
        Assert.NotEqual(result.PackageId, result.PublicationTarget!.PublicationId);
        Assert.Equal(new[] { "acquire", "get", "prepare", "allocate", "attach", "associate", "copy", "target", "move", "verify", "commit", "close", "session-close" }, fixture.Events);
        Assert.Equal(result, await service.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(1, fixture.Stager.Copies);
        Assert.Equal(1, fixture.Store.Commits);
        // A second replay also proves the early-return path releases the service gate.
        Assert.Equal(result, await service.ImportAsync(fixture.Request, CancellationToken.None));
    }

    [Theory]
    [InlineData("prepare", 0, 0)]
    [InlineData("associate", 0, 0)]
    [InlineData("target", 1, 0)]
    public async Task Unknown_ack_does_not_cross_the_next_physical_boundary(string phase, int copies, int moves)
    {
        var fixture = new Fixture();
        fixture.Store.UnknownAt = phase;
        var service = fixture.Service();
        SoftwareImportException error = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(SoftwareImportCode.RecoveryRequired, error.Code);
        Assert.Equal(SoftwareImportCommitKnowledge.Unknown, error.CommitKnowledge);
        Assert.Equal(copies, fixture.Stager.Copies);
        Assert.Equal(moves, fixture.Publisher.Moves);
        Assert.Equal(0, fixture.Store.Commits);
        if (phase == "associate")
        {
            Assert.Same(service, error.RetainedResource);
            Assert.Equal(SoftwareImportState.StagingAssociated, error.Operation!.State);
            Assert.Equal(0, fixture.Stager.Staged!.Closes);
            Assert.Equal(0, fixture.Publisher.SessionCloses);
        }
        await service.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lost_commit_ack_keeps_unknown_then_same_import_query_returns_original_package_without_reimport(bool typedReceipt)
    {
        var fixture = new Fixture();
        fixture.Store.LoseCommitAck = true;
        fixture.Store.TypedLostCommitAck = typedReceipt;
        var service = fixture.Service();
        SoftwareImportException error = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(SoftwareImportCommitKnowledge.Unknown, error.CommitKnowledge);
        Assert.NotNull(error.RetainedResource);
        Assert.Equal(1, fixture.Publisher.Moves);
        SoftwareImportReceipt? observed = await service.GetImportAsync(fixture.Request.ImportOperationId, CancellationToken.None);
        Assert.Equal(SoftwareImportState.Committed, observed!.State);
        Assert.Equal(fixture.Store.ActualPackageId, observed.PackageId);
        await service.DisposeAsync();
        await using var reopened = fixture.Service();
        Assert.Equal(observed, await reopened.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(1, fixture.Stager.Copies);
        Assert.Equal(1, fixture.Publisher.Moves);
    }

    [Fact]
    public async Task A_target_postcheck_failure_never_calls_commit_and_keeps_moved_state_for_recovery()
    {
        var fixture = new Fixture();
        fixture.Publisher.FailVerification = true;
        var service = fixture.Service();
        SoftwareImportException error = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(1, fixture.Publisher.Moves);
        Assert.Equal(0, fixture.Store.Commits);
        Assert.Equal(SoftwareImportState.PublicationTargetBound, error.Operation!.State);
        Assert.Same(service, error.RetainedResource);
        Assert.Equal(0, fixture.Stager.Staged!.Closes);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Committed_cleanup_failure_keeps_ack_and_retries_only_same_resource()
    {
        var fixture = new Fixture();
        fixture.Stager.CloseFailure = new IOException("owned-close");
        var service = fixture.Service();
        SoftwareImportException error = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(SoftwareImportCommitKnowledge.Confirmed, error.CommitKnowledge);
        Assert.Equal(SoftwareImportState.Committed, error.Operation!.State);
        Assert.Equal(SoftwareImportPhase.Cleanup, error.Phase);
        Assert.Single(error.CleanupFailures);
        Assert.Equal(0, fixture.Publisher.SessionCloses);
        SoftwareImportException retry = await Assert.ThrowsAsync<SoftwareImportException>(() => service.DisposeAsync().AsTask());
        Assert.Equal(SoftwareImportCommitKnowledge.Confirmed, retry.CommitKnowledge);
        Assert.Same(error.Operation, retry.Operation);
        Assert.Same(error, retry.InnerException);
        Assert.Equal(0, fixture.Publisher.SessionCloses);
        fixture.Stager.Staged!.CloseFailure = null;
        await service.DisposeAsync();
        Assert.Equal(3, fixture.Stager.Staged.Closes);
        Assert.Equal(1, fixture.Publisher.SessionCloses);
        Assert.Equal(1, fixture.Store.Commits);
    }

    [Fact]
    public async Task Stager_shaped_primary_cancel_is_preserved_and_cleanup_cancel_does_not_relabel_failure()
    {
        var fixture = new Fixture();
        var primary = new OperationCanceledException("primary");
        var wrapped = new SoftwareStagingException(SoftwareStagingErrorCode.CopyFailed,
            SoftwareStagingPhase.CopyFiles, primary, cleanupFailures: [new IOException("cleanup")]);
        fixture.Stager.Failure = wrapped;
        await using var service = fixture.Service();
        SoftwareImportException error = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(SoftwareImportCode.Cancelled, error.Code);
        Assert.Same(wrapped, error.InnerException);
        Assert.Single(error.CleanupFailures);
        var other = new Fixture();
        var failure = new SoftwareStagingException(SoftwareStagingErrorCode.CopyFailed,
            SoftwareStagingPhase.CopyFiles, new IOException("real-primary"), cleanupFailures: [new OperationCanceledException("cleanup")]);
        other.Stager.Failure = failure;
        await using var otherService = other.Service();
        SoftwareImportException otherError = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            otherService.ImportAsync(other.Request, CancellationToken.None));
        Assert.Equal(SoftwareImportCode.Failed, otherError.Code);
        Assert.Same(failure, otherError.InnerException);
    }

    [Fact]
    public async Task Different_intent_and_incomplete_previous_publication_never_start_another_stage()
    {
        var fixture = new Fixture();
        await using var service = fixture.Service();
        await service.ImportAsync(fixture.Request, CancellationToken.None);
        SoftwareImportException conflict = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request with { DisplayName = "other" }, CancellationToken.None));
        Assert.Equal(SoftwareImportCode.OperationConflict, conflict.Code);
        fixture.Store.Operation = fixture.Store.Operation! with { State = SoftwareImportState.PublicationTargetBound, Package = null };
        SoftwareImportException recovery = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request, CancellationToken.None));
        Assert.Equal(SoftwareImportCode.RecoveryRequired, recovery.Code);
        Assert.Equal(1, fixture.Stager.Copies);
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("wrapped")]
    [InlineData("noop")]
    public async Task Unknown_DB_child_close_holds_exact_stage_and_parent_session_until_same_child_retry_succeeds(string shape)
    {
        var fixture = new Fixture();
        var child = new UnknownChild(); // A pure disposable substitute, not a DbContext/transaction.
        var primary = new IOException("database-primary");
        var receipt = new SoftwareImportException(SoftwareImportCode.Failed, SoftwareImportPhase.Commit,
            SoftwareImportCommitKnowledge.Unknown, primary, retainedResource: child);
        if (shape == "wrapped") fixture.Store.AssociationFailure = receipt;
        else fixture.Store.CommitFailure = receipt;
        var service = fixture.Service();
        SoftwareImportException error = await Assert.ThrowsAsync<SoftwareImportException>(() =>
            service.ImportAsync(fixture.Request, CancellationToken.None));
        Exception retainedPrimary = shape == "wrapped"
            ? Assert.IsType<SoftwareStagingException>(error.InnerException).InnerException! : error.InnerException!;
        Assert.Same(receipt, retainedPrimary);
        Assert.Same(primary, retainedPrimary.InnerException);
        Assert.Equal(SoftwareImportCommitKnowledge.Unknown, error.CommitKnowledge);
        Assert.Equal(0, fixture.Stager.Staged!.Closes);
        await Assert.ThrowsAsync<SoftwareImportException>(() => service.DisposeAsync().AsTask());
        Assert.Equal(1, child.Closes);
        Assert.Equal(0, fixture.Stager.Staged.Closes);
        Assert.Equal(0, fixture.Publisher.SessionCloses);
        child.Fail = false;
        if (shape == "noop")
        {
            child.NoopAfterFailure = true;
            await Assert.ThrowsAsync<SoftwareImportException>(() => service.DisposeAsync().AsTask());
            Assert.Equal(0, fixture.Stager.Staged.Closes);
            Assert.Equal(0, fixture.Publisher.SessionCloses);
            child.AcknowledgeClosed(); // Explicit fake owner ack, NOT its Dispose flag/no-op.
        }
        await service.DisposeAsync();
        Assert.Equal(shape == "noop" ? 3 : 2, child.Closes);
        Assert.Equal(1, fixture.Stager.Staged.Closes);
        Assert.Equal(1, fixture.Publisher.SessionCloses);
    }

    private sealed class Fixture
    {
        public List<string> Events { get; } = [];
        public SoftwarePackageImportRequest Request { get; } = SoftwareImportIntentTests.Request();
        public Store Store { get; }
        public Stager Stager { get; }
        public Publisher Publisher { get; }
        public Fixture() { Store = new(Events); Stager = new(Events); Publisher = new(Events); }
        public SoftwarePackageImportService Service() => new(Store, Stager, Publisher, new Lease());
    }

    private sealed class Lease : IRootClaimLease
    {
        public SpaceContext Context => throw new InvalidOperationException("DTO snapshot is not authority");
        public RootClaimLeaseReference Reference => throw new InvalidOperationException("must remain inert");
        public void Dispose() => throw new InvalidOperationException("service must not dispose parent");
        public ValueTask DisposeAsync() => throw new InvalidOperationException("service must not dispose parent");
    }

    private sealed class Store(List<string> events) : ISoftwareImportStore
    {
        public Guid ActualPackageId { get; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public SoftwareImportReceipt? Operation { get; set; }
        public SoftwareImportIntent? Intent { get; private set; }
        public string? UnknownAt { get; set; }
        public bool LoseCommitAck { get; set; }
        public bool TypedLostCommitAck { get; set; }
        public Exception? CommitFailure { get; set; }
        public Exception? AssociationFailure { get; set; }
        public int Commits { get; private set; }
        public Task<SoftwareImportReceipt?> GetImportAsync(Guid id, CancellationToken ct)
        { events.Add("get"); return Task.FromResult(Operation); }
        public Task<PreparedImportReceipt> PrepareImportAsync(SoftwareImportIntent intent, CancellationToken ct)
        {
            events.Add("prepare"); Intent = intent;
            Operation ??= new(intent.ImportOperationId, ActualPackageId, intent.Fingerprint, SoftwareImportState.Prepared);
            return Task.FromResult(new PreparedImportReceipt(Operation, intent, Knowledge("prepare")));
        }
        public Task<StagingAssociationReceipt> RecordStagingAssociationAsync(Guid id, SoftwareStagingAssociation stage, CancellationToken ct)
        {
            events.Add("associate"); Operation = Operation! with { State = SoftwareImportState.StagingAssociated, Staging = stage };
            if (AssociationFailure is not null) throw AssociationFailure;
            return Task.FromResult(new StagingAssociationReceipt(Operation, Knowledge("associate")));
        }
        public Task<PublicationTargetReceipt> RecordPublicationTargetAsync(Guid id, SoftwarePublicationTargetBinding target, CancellationToken ct)
        {
            events.Add("target"); Operation = Operation! with { State = SoftwareImportState.PublicationTargetBound, PublicationTarget = target };
            return Task.FromResult(new PublicationTargetReceipt(Operation, Knowledge("target")));
        }
        public Task<SoftwareImportReceipt> CommitPublishedAsync(Guid id, SoftwarePublishedBinding published, CancellationToken ct)
        {
            events.Add("commit"); Commits++;
            if (CommitFailure is not null) throw CommitFailure;
            SoftwareTargetPayload payload = Intent!.Payload;
            Operation = Operation! with { State = SoftwareImportState.Committed, Published = published,
                Package = new(ActualPackageId, id, published.Target.PublicationId, published.ObservedPayloadRelativePath,
                    payload.PayloadSha256, 1, payload.TotalFileBytes, payload.FileCount, payload.DirectoryCount, 0, 1) };
            if (LoseCommitAck)
            {
                var error = new IOException("commit-ack-lost");
                if (TypedLostCommitAck) throw new SoftwareImportException(SoftwareImportCode.Failed,
                    SoftwareImportPhase.Commit, SoftwareImportCommitKnowledge.Unknown, error, Operation);
                throw error;
            }
            return Task.FromResult<SoftwareImportReceipt>(Operation!);
        }
        private SoftwareImportCommitKnowledge Knowledge(string phase) => UnknownAt == phase
            ? SoftwareImportCommitKnowledge.Unknown : SoftwareImportCommitKnowledge.Confirmed;
    }

    private sealed class Stager(List<string> events) : ISoftwarePackageStager
    {
        public int Copies { get; private set; }
        public Staged? Staged { get; private set; }
        public Exception? Failure { get; set; }
        public Exception? CloseFailure { get; set; }
        public ValueTask<ISoftwareStagedPackage> StageManagedAsync(IRootClaimLease lease, SoftwarePackagePreview source,
            SoftwarePreviewLimits limits, CancellationToken ct) => throw new InvalidOperationException("must use durable callback");
        public async ValueTask<ISoftwareStagedPackage> StageManagedAsync(IRootClaimLease lease, SoftwarePackagePreview source,
            SoftwarePreviewLimits limits, Func<SoftwareStagingAssociation, CancellationToken, ValueTask> beforeCopy, CancellationToken ct)
            => await StageManagedAsync(lease, source, limits, (association, _, token) => beforeCopy(association, token), ct);
        public async ValueTask<ISoftwareStagedPackage> StageManagedAsync(IRootClaimLease lease, SoftwarePackagePreview source,
            SoftwarePreviewLimits limits, Func<SoftwareStagingAssociation, IAsyncDisposable, CancellationToken, ValueTask> beforeCopy,
            CancellationToken ct)
        {
            events.Add("allocate");
            if (Failure is not null) throw Failure;
            Staged = new(events, SoftwareTargetPayloadPlanner.Create(source, limits)) { CloseFailure = CloseFailure };
            try
            {
                await beforeCopy(new(Staged.OperationId, Staged.OperationRoot, Staged.PayloadIdentity, Staged.PayloadPath,
                    Staged.Payload.Source, Staged.Payload), Staged, ct);
            }
            catch (Exception primary)
            {
                throw new SoftwareStagingException(SoftwareStagingErrorCode.CopyFailed, SoftwareStagingPhase.AssociateStaging,
                    primary, Staged.OperationId, Staged.OperationRoot.CanonicalPath, Staged.PayloadPath,
                    Staged.KnownOwnedPaths, childrenCleaned: false, operationReleased: false, retainedOperation: Staged);
            }
            events.Add("copy"); Copies++;
            return Staged;
        }
    }

    private sealed class Staged(List<string> events, SoftwareTargetPayload payload) : ISoftwareStagedPackage,
        ISoftwarePublicationCloseAcknowledgement
    {
        public Guid OperationId { get; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public RootIdentitySnapshot OperationRoot { get; } = new(new(1, new string('1', 32)),
            "T:/Windows/Documents/GitHub/TraceFold/.cache/tmp/software-pure-op-never-created", [], true);
        public RootIdentity PayloadIdentity { get; } = new(1, new string('2', 32));
        public string PayloadPath => OperationRoot.CanonicalPath + "/payload";
        public SoftwareTargetPayload Payload => payload;
        public IReadOnlyList<string> KnownOwnedPaths => [PayloadPath];
        public bool ChildrenCleaned => Closes > 0 && CloseFailure is null;
        public bool OperationReleased => ChildrenCleaned;
        public bool SoftwarePublicationCloseConfirmed => ChildrenCleaned && OperationReleased;
        public int Closes { get; private set; }
        public Exception? CloseFailure { get; set; }
        public void Dispose() => throw new InvalidOperationException("async only");
        public ValueTask DisposeAsync()
        { events.Add("close"); Closes++; if (CloseFailure is not null) throw CloseFailure; return ValueTask.CompletedTask; }
    }

    private sealed class Publisher(List<string> events) : ISoftwareImportPublisher
    {
        public int Moves { get; private set; }
        public bool FailVerification { get; set; }
        public int SessionCloses { get; private set; }
        public ValueTask<ISoftwareImportPublicationSession> AcquireAsync(IRootClaimLease lease, CancellationToken ct)
            => throw new InvalidOperationException("must bind resources before DB");
        public ValueTask<ISoftwareImportPublicationSession> AcquireAsync(IRootClaimLease lease, IAsyncDisposable children,
            CancellationToken ct)
        {
            Assert.IsAssignableFrom<ISoftwarePublicationCloseAcknowledgement>(children);
            events.Add("acquire");
            return ValueTask.FromResult<ISoftwareImportPublicationSession>(new Session(this, events, children));
        }
        private async ValueTask<SoftwareImportReceipt> PublishAsync(ISoftwareStagedPackage staged,
            Func<SoftwarePublicationTargetBinding, CancellationToken, ValueTask> beforeMove,
            Func<SoftwarePublishedBinding, CancellationToken, ValueTask<SoftwareImportReceipt>> commitAfterVerified, CancellationToken ct)
        {
            Guid publicationId = Guid.Parse("33333333-3333-3333-3333-333333333333");
            string relative = ".tracefold-software-publication-" + publicationId.ToString("N");
            var target = new SoftwarePublicationTargetBinding(staged.OperationId, publicationId, new(1, new string('3', 32)),
                staged.PayloadIdentity, relative, relative + "/payload", staged.Payload.PayloadSha256,
                new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero));
            await beforeMove(target, ct);
            events.Add("move"); Moves++;
            events.Add("verify");
            if (FailVerification) throw new IOException("target-postcheck-failed");
            return await commitAfterVerified(new(target, staged.PayloadIdentity, target.PlannedPayloadRelativePath, target.ObservedAtUtc), ct);
        }
        private sealed class Session(Publisher owner, List<string> events, IAsyncDisposable children) : ISoftwareImportPublicationSession
        {
            private IAsyncDisposable? _attached;
            private bool _closed;
            public void EnsureActive() { if (_closed) throw new InvalidOperationException("closed session"); }
            public void AttachStaging(IAsyncDisposable actualOwnedChain)
                => throw new InvalidOperationException("must use same early-bound children");
            public void AttachStaging(IAsyncDisposable actualStage, IAsyncDisposable sameChildren)
            { EnsureActive(); Assert.Same(children, sameChildren); events.Add("attach"); _attached = actualStage; }
            public ValueTask<SoftwareImportReceipt> PublishAsync(ISoftwareStagedPackage staged,
                Func<SoftwarePublicationTargetBinding, CancellationToken, ValueTask> beforeMove,
                Func<SoftwarePublishedBinding, CancellationToken, ValueTask<SoftwareImportReceipt>> commitAfterVerified,
                CancellationToken ct)
            {
                EnsureActive(); Assert.Same(_attached, staged);
                return owner.PublishAsync(staged, beforeMove, commitAfterVerified, ct);
            }
            public async ValueTask DisposeAsync()
            {
                await children.DisposeAsync();
                Assert.True(((ISoftwarePublicationCloseAcknowledgement)children).SoftwarePublicationCloseConfirmed);
                if (!_closed) { _closed = true; owner.SessionCloses++; events.Add("session-close"); }
            }
        }
    }

    private sealed class UnknownChild : IAsyncDisposable, ISoftwarePublicationCloseAcknowledgement
    {
        public bool Fail { get; set; } = true;
        public int Closes { get; private set; }
        public bool NoopAfterFailure { get; set; }
        public bool SoftwarePublicationCloseConfirmed { get; private set; }
        public void AcknowledgeClosed() => SoftwarePublicationCloseConfirmed = true;
        public ValueTask DisposeAsync()
        {
            Closes++;
            if (Closes > 1 && NoopAfterFailure) return ValueTask.CompletedTask;
            if (Fail) throw new IOException("child-close-unknown");
            SoftwarePublicationCloseConfirmed = true;
            return ValueTask.CompletedTask;
        }
    }
}
