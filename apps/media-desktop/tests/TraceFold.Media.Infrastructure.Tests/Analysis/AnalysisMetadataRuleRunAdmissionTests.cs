using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Persistence.Analysis;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Analysis;

public sealed class AnalysisMetadataRuleRunAdmissionTests
{
    private static readonly DateTimeOffset ScopeStartsAtUtc =
        new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ConfirmationAtUtc =
        ScopeStartsAtUtc.AddMinutes(5);

    private static readonly DateTimeOffset EvaluationAtUtc =
        ScopeStartsAtUtc.AddMinutes(10);

    private const string PhysicalBindingMismatch =
        "analysis.metadata_rule_run.physical_binding_mismatch";

    private const string GenerationUnknown =
        "analysis.metadata_rule_run.generation_unknown";

    [Theory]
    [InlineData(60, 5)]
    [InlineData(2, 2)]
    public async Task Ready_uses_the_shortest_short_grant_and_durable_consent_window(
        int durableWindowMinutes,
        int expectedWindowMinutes)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(
                TimeSpan.FromMinutes(durableWindowMinutes),
                token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "metadata-rule.png",
            displayName: "Metadata rule source",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        AnalysisConsentSourceKey source =
            await environment.ConfirmAsync(assetId, token);
        var diagnostics = new CapturingDiagnosticSink();
        var admission = new AnalysisMetadataRuleRunAdmission(
            environment.SpaceId,
            environment.CreateGate(),
            diagnostics,
            environment.Clock);
        AnalysisMetadataRuleRunRequest request =
            AnalysisMetadataRuleRunRequest.Create(source, assetId);

        AnalysisMetadataRuleRunAdmissionResult result =
            await admission.AdmitAsync(request, token);

        Assert.Equal(
            AnalysisMetadataRuleRunAdmissionStatus.Ready,
            result.Status);
        Assert.True(result.IsReady);
        Assert.Equal(request.RequestId, result.RequestId);
        AnalysisGrantPersistenceRecord grant =
            Assert.IsType<AnalysisGrantPersistenceRecord>(result.Grant);
        Assert.Equal(EvaluationAtUtc, grant.Grant.IssuedAtUtc);
        Assert.Equal(
            EvaluationAtUtc.AddMinutes(expectedWindowMinutes),
            grant.Grant.ExpiresAtUtc);
        Assert.Equal(environment.Generation, grant.SourceGeneration);
        AnalysisGrantValidationResult validation =
            Assert.IsType<AnalysisGrantValidationResult>(
                result.Validation);
        Assert.True(validation.IsValid);
        Assert.Equal(1, await environment.CountGrantsAsync(token));
        Assert.Empty(diagnostics.Reports);
    }

    [Fact]
    public async Task Same_instance_recovery_returns_the_same_history_without_new_id_or_ready()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(
                TimeSpan.FromMinutes(30),
                token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "metadata-rule-history.png",
            displayName: "Metadata rule history",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        AnalysisConsentSourceKey source =
            await environment.ConfirmAsync(assetId, token);
        var diagnostics = new CapturingDiagnosticSink();
        TestSpaceGate gate = environment.CreateGate();
        var admission = new AnalysisMetadataRuleRunAdmission(
            environment.SpaceId,
            gate,
            diagnostics,
            environment.Clock);
        AnalysisMetadataRuleRunRequest request =
            AnalysisMetadataRuleRunRequest.Create(source, assetId);

        AnalysisMetadataRuleRunAdmissionResult first =
            await admission.AdmitAsync(request, token);
        AnalysisMetadataRuleRunAdmissionResult recovered =
            await admission.AdmitAsync(request, token);

        Assert.Equal(
            AnalysisMetadataRuleRunAdmissionStatus.Ready,
            first.Status);
        Assert.Equal(
            AnalysisMetadataRuleRunAdmissionStatus.Historical,
            recovered.Status);
        Assert.Equal(first.RequestId, recovered.RequestId);
        Assert.Equal(first.GrantId, recovered.GrantId);
        Assert.NotNull(recovered.Grant);
        Assert.Null(recovered.Validation);
        Assert.False(recovered.IsReady);
        Assert.Equal(1, await environment.CountGrantsAsync(token));
        Assert.Empty(diagnostics.Reports);
    }

    [Fact]
    public async Task Physical_database_identity_drift_prevents_grant_creation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(
                TimeSpan.FromMinutes(30),
                token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "metadata-rule-drift.png",
            displayName: "Metadata rule drift",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        AnalysisConsentSourceKey source =
            await environment.ConfirmAsync(assetId, token);
        var diagnostics = new CapturingDiagnosticSink();
        TestSpaceGate gate = environment.CreateGate(
            databaseIdentity: acquisition =>
                acquisition == 1
                    ? environment.SpaceContext.DataRoot.Identity
                    : new RootIdentity(
                        volumeSerialNumber: 9,
                        new string('9', 32)));
        var admission = new AnalysisMetadataRuleRunAdmission(
            environment.SpaceId,
            gate,
            diagnostics,
            environment.Clock);
        AnalysisMetadataRuleRunRequest request =
            AnalysisMetadataRuleRunRequest.Create(source, assetId);

        AnalysisMetadataRuleRunAdmissionResult result =
            await admission.AdmitAsync(request, token);

        Assert.Equal(
            AnalysisMetadataRuleRunAdmissionStatus.Unknown,
            result.Status);
        Assert.Equal(PhysicalBindingMismatch, result.ReasonCode);
        Assert.Null(result.Grant);
        Assert.False(result.IsReady);
        Assert.Equal(0, await environment.CountGrantsAsync(token));
        AnalysisMetadataRuleRunAdmissionDiagnostic reported =
            Assert.Single(diagnostics.Reports);
        Assert.Equal(
            AnalysisMetadataRuleRunAdmissionStatus.Unknown,
            reported.Status);
        Assert.Equal(PhysicalBindingMismatch, reported.ReasonCode);
        Assert.Equal(
            PhysicalBindingMismatch,
            reported.Diagnostic.PrimaryCode);
        Assert.Null(reported.Diagnostic.PrimaryCause);
        Assert.Empty(reported.Diagnostic.CleanupFailures);
    }

    [Fact]
    public async Task Primary_failure_and_cleanup_failures_preserve_actual_close_order()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(
                TimeSpan.FromMinutes(30),
                token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "metadata-rule-diagnostic.png",
            displayName: "Metadata rule diagnostic",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        AnalysisConsentSourceKey source =
            await environment.ConfirmAsync(assetId, token);
        await environment.CorruptGenerationHashAsync(token);
        var contextCloseFailure = new InvalidOperationException(
            "test.context_cleanup");
        var spaceCloseFailure = new InvalidOperationException(
            "test.space_cleanup");
        var diagnostics = new CapturingDiagnosticSink();
        TestSpaceGate gate = environment.CreateGate(
            afterContextDispose: () => throw contextCloseFailure,
            afterSpaceDispose: () => throw spaceCloseFailure);
        var admission = new AnalysisMetadataRuleRunAdmission(
            environment.SpaceId,
            gate,
            diagnostics,
            environment.Clock);
        AnalysisMetadataRuleRunRequest request =
            AnalysisMetadataRuleRunRequest.Create(source, assetId);

        AnalysisMetadataRuleRunAdmissionResult result =
            await admission.AdmitAsync(request, token);

        Assert.Equal(
            AnalysisMetadataRuleRunAdmissionStatus.Unknown,
            result.Status);
        Assert.Equal(GenerationUnknown, result.ReasonCode);
        Assert.Null(result.Grant);
        AnalysisMetadataRuleRunAdmissionDiagnostic reported =
            Assert.Single(diagnostics.Reports);
        Assert.Equal(GenerationUnknown, reported.Diagnostic.PrimaryCode);
        AnalysisPersistenceRowException primary =
            Assert.IsType<AnalysisPersistenceRowException>(
                reported.Diagnostic.PrimaryCause);
        Assert.Equal(AnalysisPersistenceRowCodec.InvalidHash, primary.Code);
        Assert.Equal(2, reported.Diagnostic.CleanupFailures.Count);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.ContextUse,
            reported.Diagnostic.CleanupFailures[0].Stage);
        Assert.Same(
            contextCloseFailure,
            reported.Diagnostic.CleanupFailures[0].Cause);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.SpaceUse,
            reported.Diagnostic.CleanupFailures[1].Stage);
        Assert.Same(
            spaceCloseFailure,
            reported.Diagnostic.CleanupFailures[1].Cause);
        Assert.Equal(0, await environment.CountGrantsAsync(token));
    }

    private sealed class TestEnvironment : IAsyncDisposable
    {
        private readonly TimeSpan _durableWindow;

        private TestEnvironment(
            TestMediaDatabase database,
            SpaceId spaceId,
            SpaceContext spaceContext,
            AnalysisGrantSourceGeneration generation,
            MutableClock clock,
            TimeSpan durableWindow)
        {
            Database = database;
            SpaceId = spaceId;
            SpaceContext = spaceContext;
            Generation = generation;
            Clock = clock;
            _durableWindow = durableWindow;
        }

        internal TestMediaDatabase Database { get; }

        internal SpaceId SpaceId { get; }

        internal SpaceContext SpaceContext { get; }

        internal AnalysisGrantSourceGeneration Generation { get; }

        internal MutableClock Clock { get; }

        internal static async Task<TestEnvironment> CreateAsync(
            TimeSpan durableWindow,
            CancellationToken cancellationToken)
        {
            TestMediaDatabase database =
                await TestMediaDatabase.CreateAsync();
            try
            {
                await database.MigrateAsync();
                var spaceId = new SpaceId(Guid.NewGuid());
                var rootIdentity = new RootIdentity(
                    volumeSerialNumber: 1,
                    new string('2', 32));
                var dataRoot = new RootIdentitySnapshot(
                    rootIdentity,
                    Path.GetDirectoryName(database.DatabasePath)!,
                    ancestorIdentities: [],
                    ancestryVerified: true);
                var spaceContext = new SpaceContext(
                    new SpaceDescriptor(
                        spaceId,
                        "Synthetic MetadataRule admission space"),
                    dataRoot,
                    new string('A', 64));
                var generation = new AnalysisGrantSourceGeneration(
                    spaceId.Value,
                    sourceRevision: 7,
                    restoreGeneration: 1,
                    revocationGeneration: 0);
                var clock = new MutableClock(ConfirmationAtUtc);
                await using MediaDesktopDbContext context =
                    await database
                        .CreateContextFactory()
                        .CreateDbContextAsync(cancellationToken);
                context
                    .Set<AnalysisSourceGenerationPersistenceRow>()
                    .Add(
                        AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                            generation,
                            ConfirmationAtUtc));
                Assert.Equal(
                    1,
                    await context.SaveChangesAsync(cancellationToken));
                return new(
                    database,
                    spaceId,
                    spaceContext,
                    generation,
                    clock,
                    durableWindow);
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        internal TestSpaceGate CreateGate(
            Func<int, RootIdentity>? databaseIdentity = null,
            Action? afterContextDispose = null,
            Action? afterSpaceDispose = null) =>
            new(
                SpaceContext,
                Database.CreateContextFactory(),
                databaseIdentity,
                afterContextDispose,
                afterSpaceDispose);

        internal async Task<AnalysisConsentSourceKey> ConfirmAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            AnalysisConsentSourceKey source =
                AnalysisConsentSourceKey.Create(
                    SpaceId.Value,
                    AnalysisGrantSourceKind.ExplicitAssetSelection,
                    "metadata-rule-source");
            var request = new AnalysisConsentConfirmationRequest(
                Guid.NewGuid(),
                source,
                expectedAuthorizationRevision: 0,
                Generation,
                [
                    new AnalysisConsentSelectionExpectation(
                        assetId,
                        expectedMetadataVersion: 3,
                        AnalysisWholeAssetLocator.Instance)
                ],
                [AnalysisCapability.MetadataRuleCandidates],
                new AnalysisConsentTimePolicy(
                    ScopeStartsAtUtc,
                    EvaluationAtUtc.Add(_durableWindow)));
            var coordinator = new EfAnalysisConsentSourceCoordinator(
                SpaceId,
                CreateGate(),
                Clock);
            AnalysisConsentSourceCommitResult result =
                await coordinator.ConfirmAsync(
                    request,
                    cancellationToken);
            Assert.Equal(
                AnalysisConsentSourceCommitStatus.Committed,
                result.Status);
            Assert.IsType<AnalysisConsentOperationReceipt>(result.Receipt);
            Clock.Set(EvaluationAtUtc);
            return source;
        }

        internal async Task<int> CountGrantsAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            return await context
                .Set<AnalysisGrantPersistenceRow>()
                .CountAsync(cancellationToken);
        }

        internal async Task CorruptGenerationHashAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            int changed = await context
                .Set<AnalysisSourceGenerationPersistenceRow>()
                .Where(row => row.SpaceId == SpaceId.Value)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        row => row.RecordSha256,
                        new string('F', 64)),
                    cancellationToken);
            Assert.Equal(1, changed);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class TestSpaceGate(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Func<int, RootIdentity>? databaseIdentity,
        Action? afterContextDispose,
        Action? afterSpaceDispose)
        : IAnalysisGrantPersistenceSpaceGate
    {
        private int _acquisitions;

        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
            SpaceId expectedSpaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int acquisition =
                Interlocked.Increment(ref _acquisitions);
            if (expectedSpaceId != context.SpaceId)
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceSpaceUse>.Unauthorized(
                        "test.space_mismatch"));
            }
            RootIdentity identity = databaseIdentity?.Invoke(acquisition)
                ?? context.DataRoot.Identity;
            IAnalysisGrantPersistenceSpaceUse use =
                new TestSpaceUse(
                    context,
                    contexts,
                    identity,
                    afterContextDispose,
                    afterSpaceDispose);
            return ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Verified(use));
        }
    }

    private sealed class TestSpaceUse(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        RootIdentity databaseIdentity,
        Action? afterContextDispose,
        Action? afterSpaceDispose)
        : IAnalysisGrantPersistenceSpaceUse
    {
        private readonly TestRootClaimLease _lease = new(context);
        private int _opened;

        public SpaceContext Context { get; } = context;

        public RootIdentity DatabaseIdentity { get; } = databaseIdentity;

        public IRootClaimLease ManagedLease => _lease;

        public async ValueTask<IAnalysisGrantPersistenceContextUse>
            OpenContextAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref _opened, 1) != 0)
            {
                throw new InvalidOperationException(
                    "test.space_context_single_use");
            }
            MediaDesktopDbContext context = await contexts
                .CreateDbContextAsync(cancellationToken);
            return new TestContextUse(
                context,
                afterContextDispose);
        }

        public async ValueTask DisposeAsync()
        {
            await _lease.DisposeAsync();
            afterSpaceDispose?.Invoke();
        }
    }

    private sealed class TestContextUse(
        MediaDesktopDbContext context,
        Action? afterDispose)
        : IAnalysisGrantPersistenceContextUse
    {
        public MediaDesktopDbContext Context { get; } = context;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            afterDispose?.Invoke();
        }
    }

    private sealed class TestRootClaimLease : IRootClaimLease
    {
        private int _disposed;

        internal TestRootClaimLease(SpaceContext context)
        {
            Context = context;
            Reference = new RootClaimLeaseReference(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity);
        }

        public SpaceContext Context { get; }

        public RootClaimLeaseReference Reference { get; }

        public void Dispose() =>
            Interlocked.Exchange(ref _disposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MutableClock(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        internal void Set(DateTimeOffset utcNow) => _utcNow = utcNow;
    }

    private sealed class CapturingDiagnosticSink
        : IAnalysisMetadataRuleRunAdmissionDiagnosticSink
    {
        private readonly List<AnalysisMetadataRuleRunAdmissionDiagnostic>
            _reports = [];

        internal IReadOnlyList<AnalysisMetadataRuleRunAdmissionDiagnostic>
            Reports => _reports;

        public ValueTask ReceiveAsync(
            AnalysisMetadataRuleRunAdmissionDiagnostic diagnostic)
        {
            _reports.Add(diagnostic);
            return ValueTask.CompletedTask;
        }
    }
}
