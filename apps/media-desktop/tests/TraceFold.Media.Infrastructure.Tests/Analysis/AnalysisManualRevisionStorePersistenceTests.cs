using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Persistence.Analysis;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Analysis;

/// <summary>
/// The current Manual mapping is intentionally dormant. These tests cover the
/// real row codecs/rules, the actual sealed unregistered context, and currently
/// reachable fail-closed boundaries without inventing a test-local model.
///
/// DeferredUntilMappingRegistered_NotRun:
/// successful append and CAS, database constraints, revision/head atomicity,
/// granted append authority, and unknown-commit retry require the dormant model
/// to be registered with a migration and a real injectable space/append boundary.
/// Transaction/connection and append-authority close failures are likewise
/// unreachable while the model check precedes transaction and authority.
/// </summary>
public sealed class AnalysisManualRevisionStorePersistenceTests
{
    [Fact]
    public void Row_codecs_roundtrip_manual_state_and_reject_tampering()
    {
        ManualFixture fixture = ManualFixture.Create();

        AnalysisManualHeadPersistenceRow headRow =
            AnalysisManualPersistenceRowCodec.EncodeHead(fixture.Head);
        AnalysisManualRevisionPersistenceRow revisionRow =
            AnalysisManualPersistenceRowCodec.EncodeRevision(
                fixture.Revision);

        AnalysisManualHead decodedHead =
            AnalysisManualPersistenceRowCodec.DecodeHead(headRow);
        AnalysisManualRevision decodedRevision =
            AnalysisManualPersistenceRowCodec.DecodeRevision(revisionRow);

        Assert.Equal(fixture.Head, decodedHead);
        Assert.Equal(fixture.Revision.Scope, decodedRevision.Scope);
        Assert.Equal(
            fixture.Revision.CreatedAgainst,
            decodedRevision.CreatedAgainst);
        Assert.Equal(fixture.Revision.Kind, decodedRevision.Kind);
        Assert.Equal(fixture.Revision.Revision, decodedRevision.Revision);
        Assert.Equal(
            fixture.Revision.CanonicalValueJson,
            decodedRevision.CanonicalValueJson);
        Assert.Equal(
            fixture.Revision.ValueSha256,
            decodedRevision.ValueSha256);

        var corruptHead = AnalysisManualPersistenceRowCodec.EncodeHead(
            fixture.Head);
        corruptHead.RecordSha256 = new string('F', 64);
        Assert.Throws<AnalysisPersistenceRowException>(
            () => AnalysisManualPersistenceRowCodec.DecodeHead(corruptHead));

        var corruptRevision =
            AnalysisManualPersistenceRowCodec.EncodeRevision(
                fixture.Revision);
        corruptRevision.ValueSha256 = new string('F', 64);
        Assert.Throws<AnalysisPersistenceRowException>(
            () => AnalysisManualPersistenceRowCodec.DecodeRevision(
                corruptRevision));
    }

    [Fact]
    public void Append_request_and_manual_fingerprint_enforce_head_rules()
    {
        ManualFixture fixture = ManualFixture.Create();
        var request = new AnalysisManualAppendRequest(
            fixture.Revision,
            expectedHeadRevision: 0,
            expectedHeadRevisionId: null);

        Assert.Equal(fixture.Revision, request.Revision);
        Assert.Equal(0, request.ExpectedHeadRevision);
        Assert.Null(request.ExpectedHeadRevisionId);

        AnalysisManualRevision second = fixture.CreateRevision(
            AnalysisManualRevisionKind.Confirmation,
            revision: 2,
            supersedesRevisionId: fixture.Revision.RevisionId);
        var secondRequest = new AnalysisManualAppendRequest(
            second,
            expectedHeadRevision: 1,
            fixture.Revision.RevisionId);
        Assert.Equal(2, secondRequest.Revision.Revision);

        Assert.Throws<AnalysisContractException>(
            () => new AnalysisManualAppendRequest(
                second,
                expectedHeadRevision: 0,
                expectedHeadRevisionId: null));
        Assert.Throws<AnalysisContractException>(
            () => new AnalysisManualAppendRequest(
                second,
                expectedHeadRevision: 1,
                expectedHeadRevisionId: null));

        string emptyFingerprint = AnalysisManualStateFingerprint.Compute(
            fixture.Scope,
            head: null);
        Assert.Equal(
            emptyFingerprint,
            AnalysisManualStateFingerprint.Compute(
                fixture.Scope,
                head: null));
        Assert.NotEqual(
            emptyFingerprint,
            AnalysisManualStateFingerprint.Compute(
                fixture.Scope,
                fixture.Head));
    }

    [Fact]
    public async Task Current_sealed_context_reports_manual_model_unavailable()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await using MediaDesktopDbContext context =
            await database
                .CreateContextFactory()
                .CreateDbContextAsync(token);

        AnalysisManualModelAvailability availability =
            AnalysisManualTransactionReader.CheckModel(context);

        Assert.False(availability.IsAvailable);
        Assert.Equal(
            AnalysisManualTransactionReader.ModelUnavailableReason,
            availability.ReasonCode);
        Assert.Null(
            context.Model.FindEntityType(
                typeof(AnalysisManualHeadPersistenceRow)));
        Assert.Null(
            context.Model.FindEntityType(
                typeof(AnalysisManualRevisionPersistenceRow)));
    }

    [Fact]
    public async Task Borrowed_reader_returns_model_unavailable_before_query()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await using MediaDesktopDbContext context =
            await database
                .CreateContextFactory()
                .CreateDbContextAsync(token);
        await using var transaction =
            await context.Database.BeginTransactionAsync(token);
        ManualFixture fixture = ManualFixture.Create();

        AnalysisManualTransactionReadResult<AnalysisManualHead> head =
            await AnalysisManualTransactionReader.ReadHeadAsync(
                context,
                transaction,
                fixture.Scope,
                token);
        AnalysisManualTransactionReadResult<
            IReadOnlyList<AnalysisManualRevision>> history =
            await AnalysisManualTransactionReader.ReadHistoryAsync(
                context,
                transaction,
                fixture.Scope,
                token);
        AnalysisManualTransactionReadResult<AnalysisManualTransactionState>
            state = await AnalysisManualTransactionReader.ReadStateAsync(
                context,
                transaction,
                fixture.Scope,
                token);
        AnalysisManualTransactionReadResult<AnalysisManualRevision>
            revision = await AnalysisManualTransactionReader.FindRevisionAsync(
                context,
                transaction,
                fixture.Revision.RevisionId,
                token);

        AssertManualModelUnavailable(head);
        AssertManualModelUnavailable(history);
        AssertManualModelUnavailable(state);
        AssertManualModelUnavailable(revision);
    }

    [Fact]
    public async Task Store_read_surfaces_fail_closed_without_space_authority()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ManualFixture fixture = ManualFixture.Create();
        var store = new EfAnalysisManualRevisionStore(fixture.SpaceId);

        AnalysisManualHeadResult head = await store.ReadHeadAsync(
            fixture.Scope,
            token);
        AnalysisManualRevisionStoreException read =
            await Assert.ThrowsAsync<AnalysisManualRevisionStoreException>(
                () => store.ReadAsync(fixture.Scope, token));

        Assert.Equal(AnalysisJobReadStatus.Unknown, head.Status);
        Assert.Equal(
            "analysis.manual.space_access_unavailable",
            head.ReasonCode);
        Assert.Equal(
            "analysis.manual.space_access_unavailable",
            read.Failure.Code);
        Assert.Same(read.Failure, store.LastFailure);

        AnalysisManualScope otherScope = fixture.CreateScope(
            spaceId: Guid.NewGuid(),
            assetId: fixture.Scope.AssetId);
        AnalysisManualHeadResult otherHead = await store.ReadHeadAsync(
            otherScope,
            token);
        AnalysisManualRevisionStoreException otherRead =
            await Assert.ThrowsAsync<AnalysisManualRevisionStoreException>(
                () => store.ReadAsync(otherScope, token));

        Assert.Equal(AnalysisJobReadStatus.Unknown, otherHead.Status);
        Assert.Equal("analysis.manual.space_mismatch", otherHead.ReasonCode);
        Assert.Equal("analysis.manual.space_mismatch", otherRead.Failure.Code);
    }

    [Fact]
    public async Task Actual_store_reaches_unregistered_model_failure_through_real_context_gate()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ManualFixture fixture = ManualFixture.Create();
        SpaceContext spaceContext =
            CreateSpaceContext(database.DatabasePath, fixture);
        var gate = new ManualStoreSpaceGate(
            spaceContext,
            database.CreateContextFactory());
        var store = new EfAnalysisManualRevisionStore(
            fixture.SpaceId,
            gate);
        var request = new AnalysisManualAppendRequest(
            fixture.Revision,
            expectedHeadRevision: 0,
            expectedHeadRevisionId: null);
        string before = FileSha256(database.DatabasePath);

        AnalysisManualHeadResult head =
            await store.ReadHeadAsync(fixture.Scope, token);
        AnalysisManualRevisionStoreException read =
            await Assert.ThrowsAsync<AnalysisManualRevisionStoreException>(
                () => store.ReadAsync(fixture.Scope, token));
        AnalysisManualAppendResult append =
            await store.AppendIfHeadAsync(request, token);
        string after = FileSha256(database.DatabasePath);

        Assert.Equal(AnalysisJobReadStatus.Unknown, head.Status);
        Assert.Equal(
            "analysis.manual.persistence_model_unavailable",
            head.ReasonCode);
        Assert.Equal(
            "analysis.manual.persistence_model_unavailable",
            read.Failure.Code);
        Assert.Equal(AnalysisManualAppendStatus.Unknown, append.Status);
        Assert.Equal(
            "analysis.manual.persistence_model_unavailable",
            append.ReasonCode);
        Assert.Null(append.Revision);
        Assert.Null(append.CurrentHead);
        Assert.Equal(before, after);
        Assert.Equal(3, gate.Acquisitions);
        Assert.Equal(3, gate.ContextOpens);
        Assert.Equal(3, gate.ContextCloses);
        Assert.Equal(3, gate.SpaceUseDisposals);
        Assert.Empty(store.RetainedManualCleanups);
        IReadOnlySet<string> tables = await database.ReadTableNamesAsync();
        Assert.DoesNotContain("analysis_manual_heads", tables);
        Assert.DoesNotContain("analysis_manual_revisions", tables);
    }

    [Fact]
    public async Task Context_close_failure_retains_chain_and_blocks_later_calls()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ManualFixture fixture = ManualFixture.Create();
        SpaceContext spaceContext =
            CreateSpaceContext(database.DatabasePath, fixture);
        var gate = new ManualStoreSpaceGate(
            spaceContext,
            database.CreateContextFactory(),
            failContextClose: true);
        var store = new EfAnalysisManualRevisionStore(
            fixture.SpaceId,
            gate);
        var request = new AnalysisManualAppendRequest(
            fixture.Revision,
            expectedHeadRevision: 0,
            expectedHeadRevisionId: null);
        string before = FileSha256(database.DatabasePath);

        AnalysisManualHeadResult initial =
            await store.ReadHeadAsync(fixture.Scope, token);

        Assert.Equal(AnalysisJobReadStatus.Unknown, initial.Status);
        Assert.Equal(
            "analysis.manual.persistence_model_unavailable",
            initial.ReasonCode);
        Assert.Single(store.RetainedManualCleanups);
        AnalysisManualStoreFailure firstFailure =
            Assert.IsType<AnalysisManualStoreFailure>(store.LastFailure);
        Assert.Equal(firstFailure.Code, initial.ReasonCode);
        AnalysisGrantExecutionDiagnostic diagnostic =
            Assert.IsType<AnalysisGrantExecutionDiagnostic>(
                firstFailure.Diagnostic);
        AnalysisGrantExecutionCleanupFailure cleanup =
            Assert.Single(diagnostic.CleanupFailures);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.ContextUse,
            cleanup.Stage);
        Assert.IsType<InvalidOperationException>(cleanup.Cause);
        Assert.Equal(1, gate.Acquisitions);
        Assert.Equal(1, gate.ContextOpens);
        Assert.Equal(1, gate.ContextCloses);
        Assert.Equal(0, gate.SpaceUseDisposals);

        AnalysisManualHeadResult blockedHead =
            await store.ReadHeadAsync(fixture.Scope, token);
        AnalysisManualRevisionStoreException blockedRead =
            await Assert.ThrowsAsync<AnalysisManualRevisionStoreException>(
                () => store.ReadAsync(fixture.Scope, token));
        AnalysisManualAppendResult blockedAppend =
            await store.AppendIfHeadAsync(request, token);

        Assert.Equal(AnalysisJobReadStatus.Unknown, blockedHead.Status);
        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedHead.ReasonCode);
        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedRead.Failure.Code);
        Assert.Null(blockedRead.InnerException);
        Assert.Equal(
            AnalysisManualAppendStatus.Unknown,
            blockedAppend.Status);
        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedAppend.ReasonCode);
        Assert.Same(firstFailure, store.LastFailure);
        Assert.Equal(1, gate.Acquisitions);
        Assert.Equal(1, gate.ContextOpens);
        Assert.Equal(1, gate.ContextCloses);
        Assert.Equal(0, gate.SpaceUseDisposals);
        Assert.Equal(before, FileSha256(database.DatabasePath));
        IReadOnlySet<string> tables = await database.ReadTableNamesAsync();
        Assert.DoesNotContain("analysis_manual_heads", tables);
        Assert.DoesNotContain("analysis_manual_revisions", tables);
    }

    [Fact]
    public async Task Earlier_unresolved_cleanup_is_not_overwritten_by_later_failure()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ManualFixture fixture = ManualFixture.Create();
        SpaceContext spaceContext =
            CreateSpaceContext(database.DatabasePath, fixture);
        var closeCoordinator = new ManualCloseCoordinator(token);
        var gate = new ManualStoreSpaceGate(
            spaceContext,
            database.CreateContextFactory(),
            closeCoordinator: closeCoordinator);
        var store = new EfAnalysisManualRevisionStore(
            fixture.SpaceId,
            gate);
        var request = new AnalysisManualAppendRequest(
            fixture.Revision,
            expectedHeadRevision: 0,
            expectedHeadRevisionId: null);
        string before = FileSha256(database.DatabasePath);
        TimeSpan timeout = TimeSpan.FromSeconds(10);

        Task<AnalysisManualHeadResult> firstTask =
            store.ReadHeadAsync(fixture.Scope, token);
        await closeCoordinator.FirstEntered.WaitAsync(timeout, token);
        Task<AnalysisManualHeadResult> secondTask =
            store.ReadHeadAsync(fixture.Scope, token);
        await closeCoordinator.SecondEntered.WaitAsync(timeout, token);

        closeCoordinator.ReleaseFirst();
        AnalysisManualHeadResult first =
            await firstTask.WaitAsync(timeout, token);
        IReadOnlyList<EfAnalysisManualRevisionStore.RetainedManualCleanup>
            firstRetained = store.RetainedManualCleanups;
        Assert.Single(firstRetained);
        AnalysisManualStoreFailure firstFailure =
            Assert.IsType<AnalysisManualStoreFailure>(store.LastFailure);
        Assert.Same(firstFailure, firstRetained[0].Failure);
        Assert.Equal(firstFailure.Code, first.ReasonCode);

        closeCoordinator.ReleaseSecond();
        AnalysisManualHeadResult second =
            await secondTask.WaitAsync(timeout, token);
        IReadOnlyList<EfAnalysisManualRevisionStore.RetainedManualCleanup>
            retained = store.RetainedManualCleanups;

        Assert.Equal(2, retained.Count);
        AnalysisManualStoreFailure laterFailure =
            Assert.IsType<AnalysisManualStoreFailure>(retained[1].Failure);
        Assert.NotSame(firstFailure, laterFailure);
        Assert.Same(firstFailure, store.LastFailure);
        Assert.Equal(firstFailure.Code, second.ReasonCode);
        Assert.Equal(2, gate.Acquisitions);
        Assert.Equal(2, gate.ContextOpens);
        Assert.Equal(2, gate.ContextCloses);
        Assert.Equal(0, gate.SpaceUseDisposals);

        AnalysisManualHeadResult blockedHead =
            await store.ReadHeadAsync(fixture.Scope, token);
        AnalysisManualRevisionStoreException blockedRead =
            await Assert.ThrowsAsync<AnalysisManualRevisionStoreException>(
                () => store.ReadAsync(fixture.Scope, token));
        AnalysisManualAppendResult blockedAppend =
            await store.AppendIfHeadAsync(request, token);

        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedHead.ReasonCode);
        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedRead.Failure.Code);
        Assert.NotSame(firstFailure, blockedRead.Failure);
        Assert.Null(blockedRead.InnerException);
        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedAppend.ReasonCode);
        Assert.Same(firstFailure, store.LastFailure);
        Assert.Equal(2, gate.Acquisitions);
        Assert.Equal(2, gate.ContextOpens);
        Assert.Equal(2, gate.ContextCloses);
        Assert.Equal(0, gate.SpaceUseDisposals);
        Assert.Equal(before, FileSha256(database.DatabasePath));
        IReadOnlySet<string> tables = await database.ReadTableNamesAsync();
        Assert.DoesNotContain("analysis_manual_heads", tables);
        Assert.DoesNotContain("analysis_manual_revisions", tables);
    }

    [Fact]
    public async Task Invalid_verified_space_use_blocks_all_entries_and_is_disposed()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ManualFixture fixture = ManualFixture.Create();
        SpaceContext spaceContext =
            CreateSpaceContext(database.DatabasePath, fixture);
        var gate = new ManualStoreSpaceGate(
            spaceContext,
            database.CreateContextFactory(),
            invalidLease: true);
        var store = new EfAnalysisManualRevisionStore(
            fixture.SpaceId,
            gate);
        var request = new AnalysisManualAppendRequest(
            fixture.Revision,
            expectedHeadRevision: 0,
            expectedHeadRevisionId: null);
        string before = FileSha256(database.DatabasePath);

        AnalysisManualHeadResult head =
            await store.ReadHeadAsync(fixture.Scope, token);
        AnalysisManualRevisionStoreException read =
            await Assert.ThrowsAsync<AnalysisManualRevisionStoreException>(
                () => store.ReadAsync(fixture.Scope, token));
        AnalysisManualAppendResult append =
            await store.AppendIfHeadAsync(request, token);

        Assert.Equal(AnalysisJobReadStatus.Unknown, head.Status);
        Assert.Equal(
            "analysis.manual.space_access_invalid",
            head.ReasonCode);
        Assert.Equal(
            "analysis.manual.space_access_invalid",
            read.Failure.Code);
        Assert.Equal(AnalysisManualAppendStatus.Unknown, append.Status);
        Assert.Equal(
            "analysis.manual.space_access_invalid",
            append.ReasonCode);
        Assert.Equal(3, gate.Acquisitions);
        Assert.Equal(0, gate.ContextOpens);
        Assert.Equal(0, gate.ContextCloses);
        Assert.Equal(3, gate.SpaceUseDisposals);
        Assert.Empty(store.RetainedManualCleanups);
        Assert.Equal(before, FileSha256(database.DatabasePath));
        IReadOnlySet<string> tables = await database.ReadTableNamesAsync();
        Assert.DoesNotContain("analysis_manual_heads", tables);
        Assert.DoesNotContain("analysis_manual_revisions", tables);
    }

    [Fact]
    public async Task Invalid_verified_space_use_close_failure_retains_exact_use()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ManualFixture fixture = ManualFixture.Create();
        SpaceContext spaceContext =
            CreateSpaceContext(database.DatabasePath, fixture);
        var gate = new ManualStoreSpaceGate(
            spaceContext,
            database.CreateContextFactory(),
            invalidLease: true,
            failSpaceUseDispose: true);
        var store = new EfAnalysisManualRevisionStore(
            fixture.SpaceId,
            gate);
        var request = new AnalysisManualAppendRequest(
            fixture.Revision,
            expectedHeadRevision: 0,
            expectedHeadRevisionId: null);
        string before = FileSha256(database.DatabasePath);

        AnalysisManualHeadResult head =
            await store.ReadHeadAsync(fixture.Scope, token);

        EfAnalysisManualRevisionStore.RetainedManualCleanup retained =
            Assert.Single(store.RetainedManualCleanups);
        AnalysisManualStoreFailure firstFailure =
            Assert.IsType<AnalysisManualStoreFailure>(store.LastFailure);
        Assert.Equal(AnalysisJobReadStatus.Unknown, head.Status);
        Assert.Equal(
            "analysis.manual.space_access_invalid",
            head.ReasonCode);
        Assert.Equal(firstFailure.Code, head.ReasonCode);
        Assert.Same(firstFailure, retained.Failure);
        Assert.Same(gate.LastAcquiredUse, retained.SpaceUse);
        AnalysisGrantExecutionDiagnostic diagnostic =
            Assert.IsType<AnalysisGrantExecutionDiagnostic>(
                firstFailure.Diagnostic);
        AnalysisGrantExecutionCleanupFailure cleanup =
            Assert.Single(diagnostic.CleanupFailures);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.SpaceUse,
            cleanup.Stage);
        Assert.IsType<InvalidOperationException>(cleanup.Cause);
        Assert.Equal(1, gate.Acquisitions);
        Assert.Equal(0, gate.ContextOpens);
        Assert.Equal(0, gate.ContextCloses);
        Assert.Equal(1, gate.SpaceUseDisposals);

        AnalysisManualHeadResult blockedHead =
            await store.ReadHeadAsync(fixture.Scope, token);
        AnalysisManualRevisionStoreException blockedRead =
            await Assert.ThrowsAsync<AnalysisManualRevisionStoreException>(
                () => store.ReadAsync(fixture.Scope, token));
        AnalysisManualAppendResult blockedAppend =
            await store.AppendIfHeadAsync(request, token);

        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedHead.ReasonCode);
        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedRead.Failure.Code);
        Assert.NotSame(firstFailure, blockedRead.Failure);
        Assert.Null(blockedRead.InnerException);
        Assert.Equal(
            "analysis.manual.cleanup_unknown",
            blockedAppend.ReasonCode);
        Assert.Same(firstFailure, store.LastFailure);
        Assert.Equal(1, gate.Acquisitions);
        Assert.Equal(0, gate.ContextOpens);
        Assert.Equal(0, gate.ContextCloses);
        Assert.Equal(1, gate.SpaceUseDisposals);
        Assert.Equal(before, FileSha256(database.DatabasePath));
        IReadOnlySet<string> tables = await database.ReadTableNamesAsync();
        Assert.DoesNotContain("analysis_manual_heads", tables);
        Assert.DoesNotContain("analysis_manual_revisions", tables);
    }

    [Fact]
    public async Task Append_without_available_authority_is_unknown_and_does_not_change_database()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ManualFixture fixture = ManualFixture.Create();
        string before = FileSha256(database.DatabasePath);
        IAnalysisManualRevisionStore store =
            new EfAnalysisManualRevisionStore(fixture.SpaceId);
        var request = new AnalysisManualAppendRequest(
            fixture.Revision,
            expectedHeadRevision: 0,
            expectedHeadRevisionId: null);

        AnalysisManualAppendResult result =
            await store.AppendIfHeadAsync(request, token);
        string after = FileSha256(database.DatabasePath);

        Assert.Equal(AnalysisManualAppendStatus.Unknown, result.Status);
        Assert.Equal(
            "analysis.manual.space_access_unavailable",
            result.ReasonCode);
        Assert.Null(result.Revision);
        Assert.Null(result.CurrentHead);
        Assert.Equal(before, after);
        IReadOnlySet<string> tables = await database.ReadTableNamesAsync();
        Assert.DoesNotContain("analysis_manual_heads", tables);
        Assert.DoesNotContain("analysis_manual_revisions", tables);
    }

    private static void AssertManualModelUnavailable<T>(
        AnalysisManualTransactionReadResult<T> result)
        where T : class
    {
        Assert.Equal(
            AnalysisManualTransactionReadStatus.ModelUnavailable,
            result.Status);
        Assert.Null(result.Value);
        Assert.Equal(
            AnalysisManualTransactionReader.ModelUnavailableReason,
            result.ReasonCode);
    }

    private static string FileSha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static SpaceContext CreateSpaceContext(
        string databasePath,
        ManualFixture fixture)
    {
        var rootIdentity = new RootIdentity(
            volumeSerialNumber: 1,
            new string('B', 32));
        var dataRoot = new RootIdentitySnapshot(
            rootIdentity,
            Path.GetDirectoryName(databasePath)!,
            ancestorIdentities: [],
            ancestryVerified: true);
        return new(
            new SpaceDescriptor(
                fixture.SpaceId,
                "Unregistered manual model fixture"),
            dataRoot,
            new string('C', 64));
    }

    private sealed class ManualStoreSpaceGate(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        bool invalidLease = false,
        bool failContextClose = false,
        bool failSpaceUseDispose = false,
        ManualCloseCoordinator? closeCoordinator = null)
        : IAnalysisGrantPersistenceSpaceGate
    {
        private int _acquisitions;
        private int _contextOpens;
        private int _contextCloses;
        private int _spaceUseDisposals;
        private int _spaceUseSerial;
        private IAnalysisGrantPersistenceSpaceUse? _lastAcquiredUse;

        internal int Acquisitions => Volatile.Read(ref _acquisitions);

        internal int ContextOpens => Volatile.Read(ref _contextOpens);

        internal int ContextCloses => Volatile.Read(ref _contextCloses);

        internal int SpaceUseDisposals =>
            Volatile.Read(ref _spaceUseDisposals);

        internal IAnalysisGrantPersistenceSpaceUse LastAcquiredUse =>
            Volatile.Read(ref _lastAcquiredUse)
            ?? throw new InvalidOperationException(
                "test.manual_space_use_not_acquired");

        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
            SpaceId expectedSpaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _acquisitions);
            if (expectedSpaceId != context.SpaceId)
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceSpaceUse>.Unauthorized(
                        "test.manual_space_mismatch"));
            }
            int serial = Interlocked.Increment(ref _spaceUseSerial) - 1;
            IAnalysisGrantPersistenceSpaceUse use =
                new ManualStoreSpaceUse(
                    context,
                    contexts,
                    () => Interlocked.Increment(ref _contextOpens),
                    () => Interlocked.Increment(ref _contextCloses),
                    () => Interlocked.Increment(ref _spaceUseDisposals),
                    invalidLease,
                    failContextClose,
                    failSpaceUseDispose,
                    closeCoordinator,
                    serial);
            Volatile.Write(ref _lastAcquiredUse, use);
            return ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Verified(use));
        }
    }

    private sealed class ManualStoreSpaceUse(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Action onContextOpened,
        Action onContextClosed,
        Action onSpaceUseDisposed,
        bool invalidLease,
        bool failContextClose,
        bool failSpaceUseDispose,
        ManualCloseCoordinator? closeCoordinator,
        int closeOrdinal)
        : IAnalysisGrantPersistenceSpaceUse
    {
        private readonly ManualStoreRootClaimLease _lease =
            new(context, invalidLease);
        private int _opened;

        public SpaceContext Context { get; } = context;

        public RootIdentity DatabaseIdentity { get; } = context.DataRoot.Identity;

        public IRootClaimLease ManagedLease => _lease;

        public async ValueTask<IAnalysisGrantPersistenceContextUse>
            OpenContextAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref _opened, 1) != 0)
            {
                throw new InvalidOperationException(
                    "test.manual_space_context_single_use");
            }
            MediaDesktopDbContext dbContext = await contexts
                .CreateDbContextAsync(cancellationToken);
            onContextOpened();
            return new ManualStoreContextUse(
                dbContext,
                onContextClosed,
                failContextClose,
                closeCoordinator,
                closeOrdinal);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _lease.DisposeAsync();
                if (failSpaceUseDispose)
                {
                    throw new InvalidOperationException(
                        "test.manual_space_use_close_failed");
                }
            }
            finally
            {
                onSpaceUseDisposed();
            }
        }
    }

    private sealed class ManualStoreContextUse(
        MediaDesktopDbContext context,
        Action onContextClosed,
        bool failContextClose,
        ManualCloseCoordinator? closeCoordinator,
        int closeOrdinal)
        : IAnalysisGrantPersistenceContextUse
    {
        public MediaDesktopDbContext Context { get; } = context;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            onContextClosed();
            if (closeCoordinator is not null)
            {
                await closeCoordinator.HoldAsync(closeOrdinal);
                throw new InvalidOperationException(
                    "test.manual_context_close_coordinated_failure");
            }
            if (failContextClose)
            {
                throw new InvalidOperationException(
                    "test.manual_context_close_failed");
            }
        }
    }

    private sealed class ManualCloseCoordinator(CancellationToken cancellationToken)
    {
        private static readonly TimeSpan ReleaseTimeout =
            TimeSpan.FromSeconds(10);

        private readonly TaskCompletionSource<bool> _firstEntered =
            CreateSignal();
        private readonly TaskCompletionSource<bool> _secondEntered =
            CreateSignal();
        private readonly TaskCompletionSource<bool> _firstRelease =
            CreateSignal();
        private readonly TaskCompletionSource<bool> _secondRelease =
            CreateSignal();

        internal Task FirstEntered => _firstEntered.Task;

        internal Task SecondEntered => _secondEntered.Task;

        internal void ReleaseFirst() => _firstRelease.SetResult(true);

        internal void ReleaseSecond() => _secondRelease.SetResult(true);

        internal async ValueTask HoldAsync(int closeOrdinal)
        {
            TaskCompletionSource<bool> entered;
            TaskCompletionSource<bool> release;
            if (closeOrdinal == 0)
            {
                entered = _firstEntered;
                release = _firstRelease;
            }
            else if (closeOrdinal == 1)
            {
                entered = _secondEntered;
                release = _secondRelease;
            }
            else
            {
                throw new InvalidOperationException(
                    "test.manual_context_close_ordinal");
            }
            if (!entered.TrySetResult(true))
            {
                throw new InvalidOperationException(
                    "test.manual_context_close_entered_twice");
            }
            await release.Task.WaitAsync(
                ReleaseTimeout,
                cancellationToken);
        }

        private static TaskCompletionSource<bool> CreateSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ManualStoreRootClaimLease(
        SpaceContext context,
        bool invalidIdentity)
        : IRootClaimLease
    {
        private int _disposed;

        public SpaceContext Context { get; } = context;

        public RootClaimLeaseReference Reference { get; } =
            new(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                invalidIdentity
                    ? new RootIdentity(
                        volumeSerialNumber: 2,
                        new string('D', 32))
                    : context.DataRoot.Identity);

        public void Dispose() =>
            Interlocked.Exchange(ref _disposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed record ManualFixture(
        SpaceId SpaceId,
        AnalysisManualScope Scope,
        AnalysisTargetIdentity Target,
        AnalysisManualHead Head,
        AnalysisManualRevision Revision)
    {
        internal static ManualFixture Create()
        {
            Guid spaceId = Guid.NewGuid();
            Guid assetId = Guid.NewGuid();
            var space = new SpaceId(spaceId);
            AnalysisManualScope scope = CreateScope(spaceId, assetId);
            AnalysisTargetIdentity target = AnalysisTargetIdentity.Create(
                spaceId,
                assetId,
                new string('A', 64),
                metadataVersion: 3,
                pageOrderVersion: null,
                lifecycleVersion: 1);
            AnalysisManualRevision revision = CreateRevision(
                scope,
                target,
                AnalysisManualRevisionKind.Correction,
                revision: 1,
                supersedesRevisionId: null);
            var head = new AnalysisManualHead(
                scope,
                revision.Revision,
                revision.RevisionId);
            return new(space, scope, target, head, revision);
        }

        internal AnalysisManualRevision CreateRevision(
            AnalysisManualRevisionKind kind,
            long revision,
            Guid? supersedesRevisionId) =>
            ManualFixture.CreateRevision(
                Scope,
                Target,
                kind,
                revision,
                supersedesRevisionId);

        internal AnalysisManualScope CreateScope(
            Guid? spaceId = null,
            Guid? assetId = null) =>
            ManualFixture.CreateScope(
                spaceId ?? Scope.SpaceId,
                assetId ?? Scope.AssetId);

        private static AnalysisManualScope CreateScope(
            Guid spaceId,
            Guid assetId) =>
            new(
                spaceId,
                assetId,
                AnalysisArtifactKind.MetadataTagCandidates,
                AnalysisWholeAssetLocator.Instance);

        private static AnalysisManualRevision CreateRevision(
            AnalysisManualScope scope,
            AnalysisTargetIdentity target,
            AnalysisManualRevisionKind kind,
            long revision,
            Guid? supersedesRevisionId) =>
            AnalysisManualRevision.Create(
                Guid.NewGuid(),
                scope,
                target,
                kind,
                revision,
                AnalysisMetadataManualValue.Serialize("fixture"),
                supersedesRevisionId,
                excludesMachineResult: false,
                new DateTimeOffset(
                    2026,
                    11,
                    9,
                    17,
                    0,
                    0,
                    TimeSpan.Zero));
    }
}
