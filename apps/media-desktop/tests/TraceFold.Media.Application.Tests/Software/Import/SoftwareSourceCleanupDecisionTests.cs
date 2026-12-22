using System.Reflection;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Import;

/// <summary>
/// Pure data decisions only. These fakes never access a source path, file
/// system, database, shell, process, recycle bin or publication capability.
/// </summary>
public sealed class SoftwareSourceCleanupDecisionTests
{
    private static readonly Guid ImportOperationId =
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PackageId =
        Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid StageOperationId =
        Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid PublicationId =
        Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
    private static readonly DateTimeOffset ObservedAt =
        new(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Construction_is_inert_and_the_facade_has_no_file_capability()
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);

        var service = new SoftwareSourceCleanupService(store);

        Assert.Equal(0, store.Reads);
        Assert.Equal(0, store.Keeps);
        Assert.Equal(
            new[] { "KeepAsync", "ReadAsync" },
            typeof(ISoftwareSourceCleanupService)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Select(method => method.Name)
                .OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(
            new[] { "KeepAsync", "ReadAsync" },
            typeof(ISoftwareSourceCleanupStore)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Select(method => method.Name)
                .OrderBy(name => name, StringComparer.Ordinal));
        Assert.DoesNotContain(
            typeof(ISoftwareSourceCleanupService)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance),
            method => ContainsAuthorityVerb(method.Name));
        Assert.DoesNotContain(
            typeof(ISoftwareSourceCleanupStore)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance),
            method => ContainsAuthorityVerb(method.Name));
        Assert.Throws<ArgumentNullException>(() =>
            new SoftwareSourceCleanupService(null!));
    }

    [Fact]
    public async Task Read_rejects_an_empty_identifier_before_store_access()
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);

        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(
                async () => await service.ReadAsync(
                    Guid.Empty,
                    CancellationToken.None));

        Assert.Equal(SoftwareImportCode.InvalidRequest, error.Code);
        Assert.Equal(SoftwareImportPhase.Cleanup, error.Phase);
        Assert.Equal(
            SoftwareImportCommitKnowledge.NotAttempted,
            error.CommitKnowledge);
        Assert.Equal(0, store.Reads);
    }

    [Fact]
    public async Task Cancellation_is_honored_without_store_access()
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await service.ReadAsync(
                ImportOperationId,
                cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.KeepAsync(
                Request(scenario.Observation),
                cancel.Token));

        Assert.Equal(0, store.Reads);
        Assert.Equal(0, store.Keeps);
    }

    [Fact]
    public async Task Read_returns_confirmed_not_found_without_creating_a_decision()
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario) { Current = null };
        var service = new SoftwareSourceCleanupService(store);
        using var cancellation = new CancellationTokenSource();

        SoftwareSourceCleanupObservation? result =
            await service.ReadAsync(
                ImportOperationId,
                cancellation.Token);

        Assert.Null(result);
        Assert.Equal(1, store.Reads);
        Assert.Equal(ImportOperationId, store.LastReadId);
        Assert.Equal(cancellation.Token, store.LastReadToken);
        Assert.Equal(0, store.Keeps);
    }

    [Theory]
    [InlineData(SoftwareSourceCleanupCode.NotCommitted)]
    [InlineData(SoftwareSourceCleanupCode.CommitNotConfirmed)]
    [InlineData(SoftwareSourceCleanupCode.SourceNotDirectory)]
    [InlineData(SoftwareSourceCleanupCode.PublicationMissing)]
    [InlineData(SoftwareSourceCleanupCode.RegistrationMismatch)]
    [InlineData(SoftwareSourceCleanupCode.AssetMissing)]
    [InlineData(SoftwareSourceCleanupCode.StorageRootMismatch)]
    [InlineData(SoftwareSourceCleanupCode.LifecycleNotActive)]
    public async Task Ineligible_observations_are_returned_as_data_and_never_decide_cleanup(
        string ineligibilityCode)
    {
        Scenario scenario = CreateScenario(
            eligibility: SoftwareSourceCleanupEligibility.Ineligible,
            sourceKind: ineligibilityCode
                == SoftwareSourceCleanupCode.SourceNotDirectory
                    ? SoftwarePackageSourceKind.ZipArchive
                    : SoftwarePackageSourceKind.Directory,
            ineligibilityCode: ineligibilityCode);
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);

        SoftwareSourceCleanupObservation? result =
            await service.ReadAsync(
                ImportOperationId,
                CancellationToken.None);

        Assert.Same(scenario.Observation, result);
        Assert.Equal(
            SoftwareSourceCleanupState.Kept,
            result!.State);
        Assert.Equal(
            SoftwareSourceCleanupEligibility.Ineligible,
            result.Eligibility);
        Assert.Equal(ineligibilityCode, result.IneligibilityCode);
        Assert.Equal(
            scenario.Observation.Intent.Source.SourceKind,
            result.Intent.Source.SourceKind);
        Assert.Equal(1, store.Reads);
        Assert.Equal(0, store.Keeps);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("empty-import")]
    [InlineData("empty-package")]
    [InlineData("blank-fingerprint")]
    [InlineData("short-fingerprint")]
    [InlineData("nonhex-fingerprint")]
    [InlineData("null-publication")]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("unknown")]
    public async Task Keep_rejects_invalid_or_terminal_expected_states_before_store_access(
        string shape)
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);

        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                service.KeepAsync(
                    InvalidRequest(
                        Request(scenario.Observation),
                        shape),
                    CancellationToken.None));

        Assert.Equal(SoftwareImportCode.InvalidRequest, error.Code);
        Assert.Equal(SoftwareImportPhase.Cleanup, error.Phase);
        Assert.Equal(
            SoftwareImportCommitKnowledge.NotAttempted,
            error.CommitKnowledge);
        Assert.Equal(0, store.Keeps);
        Assert.Same(
            scenario.Observation,
            store.Current);
    }

    [Fact]
    public async Task Keep_changes_Kept_to_Declined_and_same_Declined_is_idempotent()
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);
        SoftwareSourceKeepRequest firstRequest =
            Request(scenario.Observation);

        SoftwareSourceCleanupObservation first =
            await service.KeepAsync(
                firstRequest,
                CancellationToken.None);
        SoftwareSourceCleanupObservation second =
            await service.KeepAsync(
                firstRequest with
                {
                    ExpectedState =
                        SoftwareSourceCleanupState.Declined
                },
                CancellationToken.None);

        Assert.Same(first, second);
        Assert.Equal(2, store.Keeps);
        Assert.Equal(0, store.Reads);
        Assert.Equal(
            SoftwareSourceCleanupState.Declined,
            first.State);
        Assert.Equal(
            SoftwareSourceCleanupEligibility.AlreadyDeclined,
            first.Eligibility);
        Assert.Null(first.IneligibilityCode);
        Assert.Equal(ImportOperationId, first.ImportOperationId);
        Assert.Equal(PackageId, first.PackageId);
        Assert.Same(scenario.Observation.Intent, first.Intent);
        Assert.Same(
            scenario.Observation.Published,
            first.Published);
        Assert.Same(
            scenario.ImportFacts,
            store.ImportFacts);
    }

    [Theory]
    [InlineData("fingerprint")]
    [InlineData("published")]
    [InlineData("expected-state")]
    public async Task Keep_CAS_mismatches_fail_without_mutating_decision_or_import(
        string shape)
    {
        Scenario scenario = CreateScenario(
            state: shape == "expected-state"
                ? SoftwareSourceCleanupState.Declined
                : SoftwareSourceCleanupState.Kept,
            eligibility: shape == "expected-state"
                ? SoftwareSourceCleanupEligibility.AlreadyDeclined
                : SoftwareSourceCleanupEligibility.Eligible);
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);
        SoftwareSourceKeepRequest valid =
            Request(scenario.Observation);
        SoftwareSourceKeepRequest conflict = shape switch
        {
            "fingerprint" => valid with
            {
                ExpectedIntentFingerprint =
                    new string('E', 64)
            },
            "published" => valid with
            {
                ExpectedPublished =
                    valid.ExpectedPublished with
                    {
                        ObservedPayloadRelativePath =
                            "different/payload"
                    }
            },
            "expected-state" => valid with
            {
                ExpectedState =
                    SoftwareSourceCleanupState.Kept
            },
            _ => throw new InvalidOperationException()
        };

        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                service.KeepAsync(conflict, CancellationToken.None));

        Assert.Equal(
            SoftwareImportCode.OperationConflict,
            error.Code);
        Assert.Equal(SoftwareImportPhase.Cleanup, error.Phase);
        Assert.Equal(
            SoftwareImportCommitKnowledge.NotAttempted,
            error.CommitKnowledge);
        Assert.Same(scenario.Observation, store.Current);
        Assert.Same(
            scenario.ImportFacts,
            store.ImportFacts);
    }

    [Theory]
    [InlineData("operation")]
    [InlineData("package")]
    [InlineData("intent-operation")]
    [InlineData("intent-package")]
    [InlineData("fingerprint")]
    [InlineData("published")]
    [InlineData("state")]
    [InlineData("eligibility")]
    public async Task Keep_store_receipts_must_preserve_every_decision_binding(
        string shape)
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);
        SoftwareSourceCleanupObservation valid =
            scenario.Observation;
        store.KeepOverride = shape switch
        {
            "operation" => valid with
            {
                ImportOperationId = Guid.NewGuid(),
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined
            },
            "package" => valid with
            {
                PackageId = Guid.NewGuid(),
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined
            },
            "intent-operation" => valid with
            {
                Intent = CreateIntent(
                    valid.Intent.Source,
                    valid.Intent.DisplayName,
                    valid.Intent.LaunchEntries,
                    Guid.NewGuid()),
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined
            },
            "intent-package" => valid with
            {
                Intent = CreateIntent(
                    valid.Intent.Source,
                    valid.Intent.DisplayName,
                    valid.Intent.LaunchEntries,
                    valid.Intent.ImportOperationId,
                    Guid.NewGuid()),
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined
            },
            "fingerprint" => valid with
            {
                Intent = CreateIntent(
                    valid.Intent.Source,
                    valid.Intent.DisplayName + " changed",
                    valid.Intent.LaunchEntries,
                    valid.Intent.ImportOperationId,
                    valid.Intent.ProposedPackageId),
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined
            },
            "published" => valid with
            {
                Published =
                    valid.Published! with
                    {
                        ObservedPayloadRelativePath =
                            "different/payload"
                    },
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined
            },
            "state" => valid with
            {
                State = SoftwareSourceCleanupState.Kept,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined
            },
            "eligibility" => valid with
            {
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.Eligible
            },
            _ => throw new InvalidOperationException()
        };

        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                service.KeepAsync(
                    Request(valid),
                    CancellationToken.None));

        Assert.Equal(SoftwareImportCode.StoreContract, error.Code);
        Assert.Equal(SoftwareImportPhase.Cleanup, error.Phase);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Unknown,
            error.CommitKnowledge);
        Assert.Equal(1, store.Keeps);
        Assert.Same(valid, store.Current);
        Assert.Same(scenario.ImportFacts, store.ImportFacts);
    }

    [Theory]
    [InlineData(SoftwareSourceCleanupState.Completed)]
    [InlineData(SoftwareSourceCleanupState.Failed)]
    [InlineData(SoftwareSourceCleanupState.Unknown)]
    public async Task Completed_Failed_and_Unknown_are_read_only_and_cannot_be_washed_to_a_keep_decision(
        SoftwareSourceCleanupState terminalState)
    {
        Scenario scenario = CreateScenario(
            state: terminalState,
            errorCode:
                SoftwareSourceCleanupCode.DecisionUnknown);
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);

        SoftwareSourceCleanupObservation? observed =
            await service.ReadAsync(
                ImportOperationId,
                CancellationToken.None);
        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                service.KeepAsync(
                    Request(
                        scenario.Observation,
                        SoftwareSourceCleanupState.Kept),
                    CancellationToken.None));

        Assert.Same(scenario.Observation, observed);
        Assert.Equal(terminalState, observed!.State);
        Assert.Equal(
            SoftwareSourceCleanupCode.DecisionUnknown,
            observed.ErrorCode);
        Assert.Equal(
            SoftwareSourceCleanupCode.DecisionCompleted,
            error.Code);
        Assert.Equal(1, store.Reads);
        Assert.Equal(1, store.Keeps);
        Assert.Same(scenario.Observation, store.Current);
        Assert.Same(scenario.ImportFacts, store.ImportFacts);
    }

    [Fact]
    public async Task Unknown_keep_ack_preserves_the_exact_retained_owner_and_import_snapshot()
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);
        var primary = new IOException("database-primary");
        var retained = new RetainedOwner();
        var unknown = new SoftwareImportException(
            SoftwareSourceCleanupCode.DecisionUnknown,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown,
            primary,
            scenario.ImportReceipt,
            retainedResource: retained);
        store.KeepFailure = unknown;
        SoftwareImportState importState =
            scenario.ImportFacts.State;
        SoftwareImportCommitKnowledge importKnowledge =
            scenario.ImportFacts.CommitKnowledge;
        SoftwarePublishedBinding published =
            scenario.ImportFacts.Published;
        SoftwarePackageSnapshot package =
            scenario.ImportFacts.Package;
        IReadOnlyList<SoftwareImportEntry> manifest =
            scenario.ImportFacts.Manifest;
        IReadOnlyList<SoftwareLaunchEntry> launchReceipt =
            scenario.ImportFacts.LaunchReceipt;
        DateTimeOffset createdAt = scenario.ImportFacts.CreatedAtUtc;
        DateTimeOffset updatedAt = scenario.ImportFacts.UpdatedAtUtc;
        string? errorCode = scenario.ImportFacts.ErrorCode;

        SoftwareImportException exact =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                service.KeepAsync(
                    Request(scenario.Observation),
                    CancellationToken.None));
        SoftwareSourceCleanupObservation? readback =
            await service.ReadAsync(
                ImportOperationId,
                CancellationToken.None);

        Assert.Same(unknown, exact);
        Assert.Same(primary, exact.InnerException);
        Assert.Same(retained, exact.RetainedResource);
        Assert.Same(scenario.ImportReceipt, exact.Operation);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Unknown,
            exact.CommitKnowledge);
        Assert.Same(scenario.Observation, readback);
        Assert.Equal(ImportOperationId, readback!.ImportOperationId);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Confirmed,
            readback.CommitKnowledge);
        Assert.Same(scenario.Observation.Intent, readback.Intent);
        Assert.Same(
            scenario.Observation.Published,
            readback.Published);
        Assert.Equal(1, store.Reads);
        Assert.Equal(1, store.Keeps);
        Assert.Same(scenario.ImportFacts, store.ImportFacts);
        Assert.Equal(importState, store.ImportFacts.State);
        Assert.Equal(
            importKnowledge,
            store.ImportFacts.CommitKnowledge);
        Assert.Same(published, store.ImportFacts.Published);
        Assert.Same(package, store.ImportFacts.Package);
        Assert.Same(manifest, store.ImportFacts.Manifest);
        Assert.Same(
            launchReceipt,
            store.ImportFacts.LaunchReceipt);
        Assert.Equal(createdAt, store.ImportFacts.CreatedAtUtc);
        Assert.Equal(updatedAt, store.ImportFacts.UpdatedAtUtc);
        Assert.Equal(errorCode, store.ImportFacts.ErrorCode);
    }

    [Fact]
    public async Task Store_primary_failure_is_never_replaced_by_the_facade()
    {
        Scenario scenario = CreateScenario();
        var store = new DecisionStore(scenario);
        var service = new SoftwareSourceCleanupService(store);
        var failure = new IOException("read-primary");
        store.ReadFailure = failure;

        IOException exact =
            await Assert.ThrowsAsync<IOException>(
                async () => await service.ReadAsync(
                    ImportOperationId,
                    CancellationToken.None));

        Assert.Same(failure, exact);
        Assert.Equal(1, store.Reads);
        Assert.Equal(0, store.Keeps);
    }

    private static SoftwareSourceKeepRequest Request(
        SoftwareSourceCleanupObservation observation,
        SoftwareSourceCleanupState? expectedState = null) =>
        new(
            observation.ImportOperationId,
            observation.PackageId,
            observation.Intent.Fingerprint,
            observation.Published
                ?? throw new InvalidOperationException(
                    "fixture publication missing"),
            expectedState ?? observation.State);

    private static SoftwareSourceKeepRequest InvalidRequest(
        SoftwareSourceKeepRequest valid,
        string shape) => shape switch
    {
        "null" => null!,
        "empty-import" => valid with
        {
            ImportOperationId = Guid.Empty
        },
        "empty-package" => valid with
        {
            PackageId = Guid.Empty
        },
        "blank-fingerprint" => valid with
        {
            ExpectedIntentFingerprint = ""
        },
        "short-fingerprint" => valid with
        {
            ExpectedIntentFingerprint = new string('A', 63)
        },
        "nonhex-fingerprint" => valid with
        {
            ExpectedIntentFingerprint =
                new string('G', 64)
        },
        "null-publication" => valid with
        {
            ExpectedPublished = null!
        },
        "completed" => valid with
        {
            ExpectedState =
                SoftwareSourceCleanupState.Completed
        },
        "failed" => valid with
        {
            ExpectedState =
                SoftwareSourceCleanupState.Failed
        },
        "unknown" => valid with
        {
            ExpectedState =
                SoftwareSourceCleanupState.Unknown
        },
        _ => throw new InvalidOperationException()
    };

    private static Scenario CreateScenario(
        SoftwareSourceCleanupState state =
            SoftwareSourceCleanupState.Kept,
        SoftwareSourceCleanupEligibility eligibility =
            SoftwareSourceCleanupEligibility.Eligible,
        SoftwarePackageSourceKind sourceKind =
            SoftwarePackageSourceKind.Directory,
        string? errorCode = null,
        string? ineligibilityCode = null)
    {
        SoftwarePackageImportRequest request =
            Request(sourceKind) with
            {
                LaunchEntries =
                [
                    new(
                        "bin/app.exe",
                        ["--quiet", "two words"],
                        "bin")
                ]
            };
        SoftwareImportIntent intent = CreateIntent(
            request.Source,
            request.DisplayName,
            request.LaunchEntries,
            ImportOperationId,
            PackageId);
        var operationRoot = new RootIdentitySnapshot(
            new RootIdentity(1, new string('1', 32)),
            "T:/Windows/Documents/GitHub/TraceFold/.cache/tmp/software-source-cleanup-operation",
            [],
            true);
        var payloadIdentity =
            new RootIdentity(2, new string('2', 32));
        var staging = new SoftwareStagingAssociation(
            StageOperationId,
            operationRoot,
            payloadIdentity,
            operationRoot.CanonicalPath + "/payload",
            intent.Payload.Source,
            intent.Payload);
        string containerRelative =
            ".tracefold-software-publication-"
            + PublicationId.ToString("N");
        var target = new SoftwarePublicationTargetBinding(
            StageOperationId,
            PublicationId,
            new RootIdentity(3, new string('3', 32)),
            payloadIdentity,
            containerRelative,
            containerRelative + "/payload",
            intent.Payload.PayloadSha256,
            ObservedAt);
        var published = new SoftwarePublishedBinding(
            target,
            payloadIdentity,
            target.PlannedPayloadRelativePath,
            ObservedAt.AddMinutes(1));
        var package = new SoftwarePackageSnapshot(
            PackageId,
            ImportOperationId,
            PublicationId,
            target.PlannedPayloadRelativePath,
            intent.Payload.PayloadSha256,
            1,
            intent.Payload.TotalFileBytes,
            intent.Payload.FileCount,
            intent.Payload.DirectoryCount,
            MetadataVersion: 7,
            LifecycleVersion: 3);
        var importReceipt = new SoftwareImportReceipt(
            ImportOperationId,
            PackageId,
            intent.Fingerprint,
            SoftwareImportState.Committed,
            staging,
            target,
            published,
            package);
        var observation = new SoftwareSourceCleanupObservation(
            ImportOperationId,
            PackageId,
            state,
            eligibility,
            SoftwareImportCommitKnowledge.Confirmed,
            intent,
            published,
            errorCode,
            ineligibilityCode);
        var importFacts = new ImportFacts(
            importReceipt.State,
            SoftwareImportCommitKnowledge.Confirmed,
            published,
            package,
            intent.Entries,
            intent.LaunchEntries,
            ObservedAt,
            ObservedAt.AddMinutes(2),
            errorCode);
        return new(observation, importReceipt, importFacts);
    }

    private static SoftwarePackageImportRequest Request(
        SoftwarePackageSourceKind sourceKind)
    {
        if (sourceKind == SoftwarePackageSourceKind.Directory)
            return SoftwareImportIntentTests.Request();
        return new(
            ImportOperationId,
            new SoftwarePackagePreview(
                SoftwarePackageSourceKind.ZipArchive,
                "T:/Windows/Documents/GitHub/TraceFold/.cache/tmp/software-pure-source-never-created.zip",
                5,
                new string('C', 64),
                [
                    new(
                        "bin",
                        SoftwareEntryKind.Directory,
                        0,
                        zipDosLastWrite: 1),
                    new(
                        "bin/app.exe",
                        SoftwareEntryKind.File,
                        3,
                        new string('A', 64),
                        2,
                        1,
                        1)
                ],
                3,
                2,
                new string('B', 64)),
            "Package",
            []);
    }

    private static SoftwareImportIntent CreateIntent(
        SoftwarePackagePreview source,
        string displayName,
        IReadOnlyList<SoftwareLaunchEntry> launches,
        Guid importOperationId,
        Guid? packageId = null) =>
        SoftwareImportIntent.Create(
            new SoftwarePackageImportRequest(
                importOperationId,
                source,
                displayName,
                launches),
            packageId ?? PackageId);

    private static bool ContainsAuthorityVerb(string methodName) =>
        methodName.Contains(
            "Delete",
            StringComparison.OrdinalIgnoreCase)
        || methodName.Contains(
            "Move",
            StringComparison.OrdinalIgnoreCase)
        || methodName.Contains(
            "Remove",
            StringComparison.OrdinalIgnoreCase)
        || methodName.Contains(
            "Recycle",
            StringComparison.OrdinalIgnoreCase);

    private sealed record Scenario(
        SoftwareSourceCleanupObservation Observation,
        SoftwareImportReceipt ImportReceipt,
        ImportFacts ImportFacts);

    private sealed record ImportFacts(
        SoftwareImportState State,
        SoftwareImportCommitKnowledge CommitKnowledge,
        SoftwarePublishedBinding Published,
        SoftwarePackageSnapshot Package,
        IReadOnlyList<SoftwareImportEntry> Manifest,
        IReadOnlyList<SoftwareLaunchEntry> LaunchReceipt,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset UpdatedAtUtc,
        string? ErrorCode);

    private sealed class DecisionStore(Scenario scenario)
        : ISoftwareSourceCleanupStore
    {
        public SoftwareSourceCleanupObservation? Current { get; set; } =
            scenario.Observation;
        public ImportFacts ImportFacts { get; } =
            scenario.ImportFacts;
        public Exception? ReadFailure { get; set; }
        public Exception? KeepFailure { get; set; }
        public SoftwareSourceCleanupObservation? KeepOverride
        { get; set; }
        public int Reads { get; private set; }
        public int Keeps { get; private set; }
        public Guid? LastReadId { get; private set; }
        public CancellationToken LastReadToken { get; private set; }

        public Task<SoftwareSourceCleanupObservation?> ReadAsync(
            Guid importOperationId,
            CancellationToken cancellationToken)
        {
            Reads++;
            LastReadId = importOperationId;
            LastReadToken = cancellationToken;
            if (ReadFailure is not null)
                throw ReadFailure;
            return Task.FromResult(Current);
        }

        public Task<SoftwareSourceCleanupObservation> KeepAsync(
            SoftwareSourceKeepRequest request,
            CancellationToken cancellationToken)
        {
            Keeps++;
            cancellationToken.ThrowIfCancellationRequested();
            if (KeepFailure is not null)
                throw KeepFailure;
            if (KeepOverride is not null)
                return Task.FromResult(KeepOverride);
            SoftwareSourceCleanupObservation current =
                Current ?? throw Conflict();
            if (current.State is not (
                    SoftwareSourceCleanupState.Kept
                    or SoftwareSourceCleanupState.Declined))
            {
                throw new SoftwareImportException(
                    SoftwareSourceCleanupCode.DecisionCompleted,
                    SoftwareImportPhase.Cleanup,
                    SoftwareImportCommitKnowledge.Confirmed,
                    operation: scenario.ImportReceipt);
            }
            if (request.ImportOperationId
                    != current.ImportOperationId
                || request.PackageId != current.PackageId
                || !StringComparer.Ordinal.Equals(
                    request.ExpectedIntentFingerprint,
                    current.Intent.Fingerprint)
                || request.ExpectedPublished
                    != current.Published
                || request.ExpectedState != current.State)
            {
                throw Conflict();
            }
            if (current.State
                == SoftwareSourceCleanupState.Declined)
            {
                return Task.FromResult(current);
            }
            Current = current with
            {
                State = SoftwareSourceCleanupState.Declined,
                Eligibility =
                    SoftwareSourceCleanupEligibility.AlreadyDeclined,
                IneligibilityCode = null
            };
            return Task.FromResult(Current);
        }

        private static SoftwareImportException Conflict() =>
            new(
                SoftwareImportCode.OperationConflict,
                SoftwareImportPhase.Cleanup,
                SoftwareImportCommitKnowledge.NotAttempted);
    }

    private sealed class RetainedOwner : IAsyncDisposable
    {
        public ValueTask DisposeAsync() =>
            throw new InvalidOperationException(
                "pure fixture owner must not be disposed");
    }
}
