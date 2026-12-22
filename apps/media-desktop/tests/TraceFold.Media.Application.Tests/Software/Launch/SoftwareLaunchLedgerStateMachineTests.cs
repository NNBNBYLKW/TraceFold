using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Launch;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Launch;

/// <summary>
/// Pure ledger policy tests. These values are durable-data models, not process,
/// root, lease or Host-close capabilities.
/// </summary>
public sealed class SoftwareLaunchLedgerStateMachineTests
{
    private const string PublicationN = "0123456789ABCDEF0123456789ABCDEF";
    private const string PublicationPath =
        ".tracefold-software-publication-" + PublicationN + "/payload";
    private const string ConfigFingerprint =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ImportFingerprint =
        "DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD";
    private const string PayloadSha =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string ExecutableSha =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
    private const string UnknownReason = "process.create_unknown";

    private static readonly Guid LaunchId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AssetId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ImportOperationId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid PublicationId =
        Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
    private static readonly DateTimeOffset T0 =
        new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddSeconds(1);
    private static readonly DateTimeOffset T2 = T0.AddSeconds(2);
    private static readonly DateTimeOffset T3 = T0.AddSeconds(3);
    private static readonly DateTimeOffset T4 = T0.AddSeconds(4);

    [Fact]
    public void Intent_binds_independent_launch_identity_and_explicit_selection()
    {
        SoftwareLaunchLedgerIntent intent = Intent();

        SoftwareLaunchLedgerStateMachine.ValidateIntent(intent);

        Assert.Equal(LaunchId, intent.LaunchId);
        Assert.Equal(AssetId, intent.PackageId);
        Assert.Equal(AssetId, intent.MediaAssetId);
        Assert.Equal(ImportOperationId, intent.ImportOperationId);
        Assert.Equal(PublicationId, intent.PublicationId);
        Assert.Equal(2, intent.LaunchOrdinal);
        Assert.Equal(7, intent.MetadataVersion);
        Assert.Equal(11, intent.LifecycleVersion);
        Assert.Equal(ConfigFingerprint, intent.ConfigFingerprint);
        Assert.Equal(ImportFingerprint, intent.ImportFingerprint);
        Assert.Equal(PublicationPath + "/bin/app.exe", intent.RelativeExecutablePath);
        Assert.NotEqual(intent.LaunchId, intent.PackageId);
        Assert.NotEqual(intent.LaunchId, intent.ImportOperationId);
        Assert.NotEqual(intent.LaunchId, intent.PublicationId);
    }

    [Fact]
    public void Intent_from_plan_copies_selected_plan_facts_without_deriving_launch_id()
    {
        SoftwareLaunchPlan plan = Plan();
        Guid independentLaunchId =
            Guid.Parse("99999999-9999-9999-9999-999999999999");

        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(independentLaunchId, plan);

        Assert.Equal(independentLaunchId, intent.LaunchId);
        Assert.Equal(plan.PackageId, intent.PackageId);
        Assert.Equal(plan.MediaAssetId, intent.MediaAssetId);
        Assert.Equal(plan.ImportOperationId, intent.ImportOperationId);
        Assert.Equal(plan.PublicationId, intent.PublicationId);
        Assert.Equal(plan.LaunchOrdinal, intent.LaunchOrdinal);
        Assert.Equal(plan.MetadataVersion, intent.MetadataVersion);
        Assert.Equal(plan.LifecycleVersion, intent.LifecycleVersion);
        Assert.Equal(plan.IntentFingerprint, intent.ImportFingerprint);
        Assert.NotEqual(plan.IntentFingerprint, intent.ConfigFingerprint);
        Assert.Matches("^[0-9A-F]{64}$", intent.ConfigFingerprint);
        Assert.Equal(plan.RelativePayloadPath, intent.RelativePayloadPath);
        Assert.Equal(plan.PayloadSha256, intent.PayloadSha256);
        Assert.Equal(plan.PayloadVersion, intent.PayloadVersion);
        Assert.Equal(plan.RelativeExecutablePath, intent.RelativeExecutablePath);
        Assert.Equal(plan.ExecutableLength, intent.ExecutableLength);
        Assert.Equal(plan.ExecutableSha256, intent.ExecutableSha256);
    }

    [Fact]
    public void Intent_validation_rejects_invalid_or_ambiguous_identity_binding()
    {
        SoftwareLaunchLedgerIntent[] invalid =
        [
            Intent(launchId: Guid.Empty),
            Intent(packageId: Guid.Parse("77777777-7777-7777-7777-777777777777")),
            Intent(mediaAssetId: Guid.Parse("88888888-8888-8888-8888-888888888888")),
            Intent(importOperationId: Guid.Empty),
            Intent(publicationId: Guid.Parse("66666666-6666-6666-6666-666666666666")),
            Intent(launchOrdinal: -1),
            Intent(metadataVersion: -1),
            Intent(lifecycleVersion: 0),
            Intent(configFingerprint: "not-a-sha"),
            Intent(importFingerprint: "not-a-sha"),
            Intent(relativeExecutablePath: "bin/outside.exe"),
            Intent(publicationPath:
                ".tracefold-software-publication-FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF/payload")
        ];

        foreach (SoftwareLaunchLedgerIntent intent in invalid)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(
                    () => SoftwareLaunchLedgerStateMachine.ValidateIntent(intent));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidRequest,
                error.Code);
        }
    }

    [Fact]
    public void Complete_launch_configuration_distinguishes_arguments_and_working_directory()
    {
        SoftwareLaunchPlan first = Plan(["--one"], "bin");
        SoftwareLaunchPlan differentArguments = Plan(["--two"], "bin");
        SoftwareLaunchPlan differentWorkingDirectory = Plan(["--one"], "empty");
        Guid launchId = Guid.Parse("97979797-9797-9797-9797-979797979797");

        SoftwareLaunchLedgerIntent firstIntent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, first);
        SoftwareLaunchLedgerIntent argumentsIntent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, differentArguments);
        SoftwareLaunchLedgerIntent workDirectoryIntent =
            SoftwareLaunchLedgerIntent.FromPlan(
                launchId,
                differentWorkingDirectory);

        Assert.Equal(first.IntentFingerprint, differentArguments.IntentFingerprint);
        Assert.Equal(first.IntentFingerprint, differentWorkingDirectory.IntentFingerprint);
        Assert.Equal(firstIntent.ImportFingerprint, argumentsIntent.ImportFingerprint);
        Assert.Equal(firstIntent.ImportFingerprint, workDirectoryIntent.ImportFingerprint);
        Assert.NotEqual(firstIntent.ConfigFingerprint, argumentsIntent.ConfigFingerprint);
        Assert.NotEqual(firstIntent.ConfigFingerprint, workDirectoryIntent.ConfigFingerprint);
        Assert.NotEqual(argumentsIntent.ConfigFingerprint, workDirectoryIntent.ConfigFingerprint);
        Assert.NotEqual(firstIntent, argumentsIntent);
        Assert.NotEqual(firstIntent, workDirectoryIntent);
    }

    [Theory]
    [InlineData(SoftwareLaunchLedgerState.Starting, false, true)]
    [InlineData(SoftwareLaunchLedgerState.CreatedSuspended, false, true)]
    [InlineData(SoftwareLaunchLedgerState.Running, false, true)]
    [InlineData(SoftwareLaunchLedgerState.Unknown, false, true)]
    [InlineData(SoftwareLaunchLedgerState.Exited, true, false)]
    [InlineData(SoftwareLaunchLedgerState.NotStarted, true, false)]
    public void Terminal_and_nonterminal_sets_are_explicit(
        SoftwareLaunchLedgerState state,
        bool terminal,
        bool nonterminal)
    {
        Assert.Equal(
            terminal,
            SoftwareLaunchLedgerStateMachine.IsTerminal(state));
        Assert.Equal(
            nonterminal,
            SoftwareLaunchLedgerStateMachine.IsNonterminal(state));
    }

    [Fact]
    public void Starting_requires_revision_zero_and_no_process_or_terminal_artifacts()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        SoftwareLaunchLedgerStateMachine.ValidateRecord(starting);

        SoftwareLaunchLedgerRecord[] invalid =
        [
            starting with { Revision = 1 },
            starting with { ReasonCode = "unexpected" },
            starting with { ProcessMetadata = ProcessMetadata() },
            starting with
            {
                TreeExitEvidence = TreeExitEvidence()
            },
            starting with
            {
                NoProcessEvidence = NoProcessEvidence()
            }
        ];

        foreach (SoftwareLaunchLedgerRecord record in invalid)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(
                    () => SoftwareLaunchLedgerStateMachine.ValidateRecord(record));
            Assert.Equal(SoftwareLaunchLedgerErrorCode.StoreContract, error.Code);
        }
    }

    [Fact]
    public void Valid_transition_chain_increments_revision_and_preserves_launch_id()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        SoftwareLaunchProcessMetadata metadata = ProcessMetadata();
        SoftwareLaunchLedgerRecord created =
            SoftwareLaunchLedgerStateMachine.ApplyNew(
                starting,
                new SoftwareLaunchCreatedSuspendedTransition(
                    Guid.Parse("41000000-0000-0000-0000-000000000000"),
                    LaunchId,
                    0,
                    T1,
                    metadata));
        SoftwareLaunchLedgerRecord running = SoftwareLaunchLedgerStateMachine.ApplyNew(
            created,
            new SoftwareLaunchRunningTransition(
                Guid.Parse("41000000-0000-0000-0000-000000000001"),
                LaunchId,
                1,
                T2,
                metadata));
        SoftwareLaunchLedgerRecord unknown = SoftwareLaunchLedgerStateMachine.ApplyNew(
            running,
            new SoftwareLaunchUnknownTransition(
                Guid.Parse("41000000-0000-0000-0000-000000000002"),
                LaunchId,
                2,
                T3,
                UnknownReason));
        SoftwareLaunchLedgerRecord exited = SoftwareLaunchLedgerStateMachine.ApplyNew(
            unknown,
            new SoftwareLaunchExitedTransition(
                Guid.Parse("41000000-0000-0000-0000-000000000003"),
                LaunchId,
                3,
                T4,
                TreeExitEvidence()));

        Assert.Equal(
            SoftwareLaunchLedgerState.CreatedSuspended,
            created.State);
        Assert.Equal(1, created.Revision);
        Assert.Equal(SoftwareLaunchLedgerState.Running, running.State);
        Assert.Equal(2, running.Revision);
        Assert.Equal(metadata, running.ProcessMetadata);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown, unknown.State);
        Assert.Equal(3, unknown.Revision);
        Assert.Equal(metadata, unknown.ProcessMetadata);
        Assert.Equal(UnknownReason, unknown.ReasonCode);
        Assert.Equal(SoftwareLaunchLedgerState.Exited, exited.State);
        Assert.Equal(4, exited.Revision);
        Assert.Equal(LaunchId, exited.Intent.LaunchId);
        Assert.NotNull(exited.TreeExitEvidence);
    }

    [Fact]
    public void Created_suspended_receipt_must_match_transition_and_process_identity()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        SoftwareLaunchProcessMetadata metadata = ProcessMetadata();
        var transition = new SoftwareLaunchCreatedSuspendedTransition(
            Guid.Parse("41000000-0000-0000-0000-000000000010"),
            LaunchId,
            0,
            T1,
            metadata);
        SoftwareLaunchLedgerRecord exact =
            SoftwareLaunchLedgerStateMachine.ApplyNew(starting, transition);

        SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
            exact,
            transition,
            starting.Intent,
            metadata);

        AssertTransitionReceiptRejected(
            exact with
            {
                Intent = exact.Intent with
                {
                    LaunchId =
                        Guid.Parse("77777777-7777-7777-7777-777777777777")
                }
            },
            transition,
            starting.Intent,
            metadata);
        AssertTransitionReceiptRejected(
            exact with { Revision = 0 },
            transition,
            starting.Intent,
            metadata);
        AssertTransitionReceiptRejected(
            exact with
            {
                ProcessMetadata = metadata with
                {
                    ProcessCreationTimeUtcFileTime = 2
                }
            },
            transition,
            starting.Intent,
            metadata);
        AssertTransitionReceiptRejected(
            exact,
            transition with { TransitionId = Guid.Empty },
            starting.Intent,
            metadata);
    }

    [Fact]
    public void Running_receipt_requires_exact_process_metadata_and_transition_fence()
    {
        SoftwareLaunchProcessMetadata metadata = ProcessMetadata();
        SoftwareLaunchLedgerRecord created = SoftwareLaunchLedgerStateMachine.ApplyNew(
            Record(SoftwareLaunchLedgerState.Starting, revision: 0),
            new SoftwareLaunchCreatedSuspendedTransition(
                Guid.Parse("41000000-0000-0000-0000-000000000011"),
                LaunchId,
                0,
                T1,
                metadata));
        var transition = new SoftwareLaunchRunningTransition(
            Guid.Parse("41000000-0000-0000-0000-000000000012"),
            LaunchId,
            1,
            T2,
            metadata);
        SoftwareLaunchLedgerRecord exact =
            SoftwareLaunchLedgerStateMachine.ApplyNew(created, transition);

        SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
            exact,
            transition,
            created.Intent,
            metadata);

        AssertTransitionReceiptRejected(
            exact with { ProcessMetadata = null },
            transition,
            created.Intent,
            metadata);
        AssertTransitionReceiptRejected(
            exact with { UpdatedAtUtc = T1 },
            transition,
            created.Intent,
            metadata);
        SoftwareLaunchProcessMetadata otherMetadata =
            metadata with { ProcessId = 2 };
        var otherTransition = transition with
        {
            ProcessMetadata = otherMetadata
        };
        AssertTransitionReceiptRejected(
            SoftwareLaunchLedgerStateMachine.ApplyNew(
                created,
                otherTransition),
            otherTransition,
            created.Intent,
            metadata);
    }

    [Fact]
    public void Unknown_receipt_must_match_reason_timeline_and_process_owner()
    {
        SoftwareLaunchProcessMetadata metadata = ProcessMetadata();
        SoftwareLaunchLedgerRecord created = SoftwareLaunchLedgerStateMachine.ApplyNew(
            Record(SoftwareLaunchLedgerState.Starting, revision: 0),
            new SoftwareLaunchCreatedSuspendedTransition(
                Guid.Parse("41000000-0000-0000-0000-000000000013"),
                LaunchId,
                0,
                T1,
                metadata));
        var transition = new SoftwareLaunchUnknownTransition(
            Guid.Parse("41000000-0000-0000-0000-000000000014"),
            LaunchId,
            1,
            T2,
            UnknownReason,
            metadata);
        SoftwareLaunchLedgerRecord exact =
            SoftwareLaunchLedgerStateMachine.ApplyNew(created, transition);

        SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
            exact,
            transition,
            created.Intent,
            metadata);

        AssertTransitionReceiptRejected(
            exact with { ReasonCode = "process.other_unknown" },
            transition,
            created.Intent,
            metadata);
        AssertTransitionReceiptRejected(
            exact with { ProcessMetadata = metadata with { ProcessId = 2 } },
            transition,
            created.Intent,
            metadata);
        SoftwareLaunchProcessMetadata otherMetadata =
            metadata with { ProcessId = 2 };
        var otherTransition = transition with
        {
            ProcessMetadata = otherMetadata
        };
        AssertTransitionReceiptRejected(
            SoftwareLaunchLedgerStateMachine.ApplyNew(
                created,
                otherTransition),
            otherTransition,
            created.Intent,
            metadata);
    }

    [Fact]
    public void Exited_receipt_must_match_process_and_exact_tree_evidence()
    {
        SoftwareLaunchProcessMetadata metadata = ProcessMetadata();
        SoftwareLaunchLedgerRecord running = SoftwareLaunchLedgerStateMachine.ApplyNew(
            SoftwareLaunchLedgerStateMachine.ApplyNew(
                Record(SoftwareLaunchLedgerState.Starting, revision: 0),
                new SoftwareLaunchCreatedSuspendedTransition(
                    Guid.Parse("41000000-0000-0000-0000-000000000015"),
                    LaunchId,
                    0,
                    T1,
                    metadata)),
            new SoftwareLaunchRunningTransition(
                Guid.Parse("41000000-0000-0000-0000-000000000016"),
                LaunchId,
                1,
                T2,
                metadata));
        SoftwareLaunchControlledTreeExitEvidence evidence =
            TreeExitEvidence();
        var transition = new SoftwareLaunchExitedTransition(
            Guid.Parse("41000000-0000-0000-0000-000000000017"),
            LaunchId,
            2,
            T3,
            evidence);
        SoftwareLaunchLedgerRecord exact =
            SoftwareLaunchLedgerStateMachine.ApplyNew(running, transition);

        SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
            exact,
            transition,
            running.Intent,
            metadata);

        AssertTransitionReceiptRejected(
            exact with { ProcessMetadata = metadata with { ProcessId = 2 } },
            transition,
            running.Intent,
            metadata);
        AssertTransitionReceiptRejected(
            exact with
            {
                TreeExitEvidence = evidence with
                {
                    EvidenceId =
                        Guid.Parse("55555555-5555-5555-5555-555555555556")
                }
            },
            transition,
            running.Intent,
            metadata);
        AssertTransitionReceiptRejected(
            exact with { Revision = 2 },
            transition,
            running.Intent,
            metadata);
    }

    [Fact]
    public void Starting_cannot_transition_directly_to_running()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);

        SoftwareLaunchLedgerException error =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ApplyNew(
                    starting,
                    new SoftwareLaunchRunningTransition(
                        Guid.Parse("41000000-0000-0000-0000-000000000004"),
                        LaunchId,
                        0,
                        T1,
                        ProcessMetadata())));

        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            error.Code);
    }

    [Fact]
    public void Starting_can_become_not_started_only_with_no_process_evidence()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        SoftwareLaunchNoProcessCreatedEvidence evidence = NoProcessEvidence();

        SoftwareLaunchLedgerRecord notStarted = SoftwareLaunchLedgerStateMachine.ApplyNew(
            starting,
            new SoftwareLaunchNotStartedTransition(
                Guid.Parse("42000000-0000-0000-0000-000000000001"),
                LaunchId,
                0,
                T1,
                evidence));

        Assert.Equal(SoftwareLaunchLedgerState.NotStarted, notStarted.State);
        Assert.Equal(evidence, notStarted.NoProcessEvidence);
        Assert.Null(notStarted.ProcessMetadata);
        Assert.Null(notStarted.TreeExitEvidence);
    }

    [Fact]
    public void Process_metadata_alone_never_supplies_tree_exit_evidence()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running,
            revision: 1,
            processMetadata: ProcessMetadata());

        SoftwareLaunchLedgerException error =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ApplyNew(
                    running,
                    new SoftwareLaunchExitedTransition(
                        Guid.Parse("43000000-0000-0000-0000-000000000001"),
                        LaunchId,
                        1,
                        T2,
                        null!)));

        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            error.Code);
        Assert.True(SoftwareLaunchLedgerStateMachine.IsNonterminal(running.State));
        Assert.NotNull(running.ProcessMetadata);
        Assert.Null(running.TreeExitEvidence);
    }

    [Fact]
    public void Tree_exit_evidence_must_match_current_launch_and_config()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        Guid otherLaunchId =
            Guid.Parse("98989898-9898-9898-9898-989898989898");
        string otherConfig = new('B', 64);
        SoftwareLaunchControlledTreeExitEvidence[] mismatchedEvidence =
        [
            new(
                Guid.Parse("43000000-0000-0000-0000-000000000002"),
                otherLaunchId,
                ConfigFingerprint),
            new(
                Guid.Parse("43000000-0000-0000-0000-000000000003"),
                LaunchId,
                otherConfig),
            new(
                Guid.Empty,
                LaunchId,
                otherConfig)
        ];

        foreach (SoftwareLaunchControlledTreeExitEvidence evidence in mismatchedEvidence)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(() =>
                    SoftwareLaunchLedgerStateMachine.ApplyNew(
                        starting,
                        new SoftwareLaunchExitedTransition(
                            Guid.NewGuid(),
                            LaunchId,
                            0,
                            T1,
                            evidence)));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                error.Code);

            SoftwareLaunchLedgerException storedError =
                Assert.Throws<SoftwareLaunchLedgerException>(() =>
                    SoftwareLaunchLedgerStateMachine.ValidateRecord(
                        Record(
                            SoftwareLaunchLedgerState.Exited,
                            revision: 1,
                            treeExitEvidence: evidence)));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                storedError.Code);
        }
    }

    [Fact]
    public void Not_started_is_not_a_running_or_unknown_exit_substitute()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running,
            revision: 1,
            processMetadata: ProcessMetadata());
        SoftwareLaunchLedgerRecord unknown = Record(
            SoftwareLaunchLedgerState.Unknown,
            revision: 1,
            reasonCode: UnknownReason,
            processMetadata: ProcessMetadata());

        foreach (SoftwareLaunchLedgerRecord current in new[] { running, unknown })
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(() =>
                    SoftwareLaunchLedgerStateMachine.ApplyNew(
                        current,
                        new SoftwareLaunchNotStartedTransition(
                            Guid.Parse("44000000-0000-0000-0000-000000000001"),
                            LaunchId,
                            1,
                            T2,
                            NoProcessEvidence())));

            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                error.Code);
        }
    }

    [Fact]
    public void No_process_evidence_must_match_current_launch_and_config()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        Guid otherLaunchId =
            Guid.Parse("99999999-9999-9999-9999-999999999999");
        string otherConfig = new('C', 64);
        SoftwareLaunchNoProcessCreatedEvidence[] mismatchedEvidence =
        [
            new(
                Guid.Parse("44000000-0000-0000-0000-000000000002"),
                otherLaunchId,
                ConfigFingerprint,
                SoftwareLaunchNotStartedReason.CancelledBeforeProcessCreation),
            new(
                Guid.Parse("44000000-0000-0000-0000-000000000003"),
                LaunchId,
                otherConfig,
                SoftwareLaunchNotStartedReason.CancelledBeforeProcessCreation),
            new(
                Guid.Empty,
                LaunchId,
                otherConfig,
                SoftwareLaunchNotStartedReason.CancelledBeforeProcessCreation)
        ];

        foreach (SoftwareLaunchNoProcessCreatedEvidence evidence in mismatchedEvidence)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(() =>
                    SoftwareLaunchLedgerStateMachine.ApplyNew(
                        starting,
                        new SoftwareLaunchNotStartedTransition(
                            Guid.NewGuid(),
                            LaunchId,
                            0,
                            T1,
                            evidence)));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                error.Code);

            SoftwareLaunchLedgerException storedError =
                Assert.Throws<SoftwareLaunchLedgerException>(() =>
                    SoftwareLaunchLedgerStateMachine.ValidateRecord(
                        Record(
                            SoftwareLaunchLedgerState.NotStarted,
                            revision: 1,
                            noProcessEvidence: evidence)));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                storedError.Code);
        }
    }

    [Fact]
    public void Unknown_requires_a_reason_and_remains_nonterminal()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);

        SoftwareLaunchLedgerException invalidReason =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ApplyNew(
                    starting,
                    new SoftwareLaunchUnknownTransition(
                        Guid.Parse("45000000-0000-0000-0000-000000000001"),
                        LaunchId,
                        0,
                        T1,
                        "INVALID REASON")));
        SoftwareLaunchLedgerRecord unknown = SoftwareLaunchLedgerStateMachine.ApplyNew(
            starting,
            new SoftwareLaunchUnknownTransition(
                Guid.Parse("45000000-0000-0000-0000-000000000002"),
                LaunchId,
                0,
                T1,
                UnknownReason));

        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            invalidReason.Code);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown, unknown.State);
        Assert.Equal(LaunchId, unknown.Intent.LaunchId);
        Assert.True(SoftwareLaunchLedgerStateMachine.IsNonterminal(unknown.State));
    }

    [Fact]
    public void Unknown_cannot_be_restarted_as_running_and_keeps_launch_identity()
    {
        SoftwareLaunchLedgerRecord unknown = Record(
            SoftwareLaunchLedgerState.Unknown,
            revision: 1,
            reasonCode: UnknownReason);

        SoftwareLaunchLedgerException error =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ApplyNew(
                    unknown,
                    new SoftwareLaunchRunningTransition(
                        Guid.Parse("45000000-0000-0000-0000-000000000003"),
                        LaunchId,
                        1,
                        T2)));

        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            error.Code);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown, unknown.State);
        Assert.Equal(LaunchId, unknown.Intent.LaunchId);
    }

    [Fact]
    public void Transition_target_states_are_explicit_and_unknown_subtypes_are_rejected()
    {
        SoftwareLaunchLedgerTransition[] transitions =
        [
            new SoftwareLaunchCreatedSuspendedTransition(
                Guid.NewGuid(),
                LaunchId,
                0,
                T1,
                ProcessMetadata()),
            new SoftwareLaunchRunningTransition(Guid.NewGuid(), LaunchId, 0, T1),
            new SoftwareLaunchUnknownTransition(
                Guid.NewGuid(),
                LaunchId,
                0,
                T1,
                UnknownReason),
            new SoftwareLaunchExitedTransition(
                Guid.NewGuid(),
                LaunchId,
                0,
                T1,
                TreeExitEvidence()),
            new SoftwareLaunchNotStartedTransition(
                Guid.NewGuid(),
                LaunchId,
                0,
                T1,
                NoProcessEvidence())
        ];
        SoftwareLaunchLedgerState[] expected =
        [
            SoftwareLaunchLedgerState.CreatedSuspended,
            SoftwareLaunchLedgerState.Running,
            SoftwareLaunchLedgerState.Unknown,
            SoftwareLaunchLedgerState.Exited,
            SoftwareLaunchLedgerState.NotStarted
        ];

        Assert.Equal(
            expected,
            transitions.Select(SoftwareLaunchLedgerStateMachine.TargetState));
        SoftwareLaunchLedgerException error =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.TargetState(
                    new CustomTransition(
                        Guid.NewGuid(),
                        LaunchId,
                        0,
                        T1)));
        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            error.Code);
    }

    [Fact]
    public void Transition_guards_reject_stale_identity_time_and_terminal_state()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        SoftwareLaunchCreatedSuspendedTransition valid = new(
            Guid.Parse("46000000-0000-0000-0000-000000000001"),
            LaunchId,
            0,
            T1,
            ProcessMetadata());
        SoftwareLaunchLedgerRecord exited = Record(
            SoftwareLaunchLedgerState.Exited,
            revision: 1,
            treeExitEvidence: TreeExitEvidence());

        SoftwareLaunchLedgerTransition[] invalidTransitions =
        [
            valid with { TransitionId = Guid.Empty },
            valid with
            {
                LaunchId = Guid.Parse("88888888-8888-8888-8888-888888888888")
            },
            valid with { ExpectedRevision = 1 },
            valid with { RecordedAtUtc = T0.AddTicks(-1) },
            new CustomTransition(
                Guid.Parse("46000000-0000-0000-0000-000000000002"),
                LaunchId,
                0,
                T1)
        ];

        foreach (SoftwareLaunchLedgerTransition transition in invalidTransitions)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(
                    () => SoftwareLaunchLedgerStateMachine.ApplyNew(
                        starting,
                        transition));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                error.Code);
        }

        SoftwareLaunchLedgerException terminalError =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ApplyNew(exited, valid));
        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            terminalError.Code);
    }

    [Fact]
    public void Process_metadata_shape_is_validated_but_remains_historical_data()
    {
        SoftwareLaunchLedgerRecord valid = Record(
            SoftwareLaunchLedgerState.Running,
            revision: 1,
            processMetadata: ProcessMetadata());
        SoftwareLaunchLedgerStateMachine.ValidateRecord(valid);

        SoftwareLaunchProcessMetadata[] invalid =
        [
            new(0, 1, "job:owned"),
            new(1, 0, "job:owned"),
            new(1, 1, "job\u0001owned"),
            new(1, 1, new string('j', 257))
        ];
        foreach (SoftwareLaunchProcessMetadata metadata in invalid)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(() =>
                    SoftwareLaunchLedgerStateMachine.ValidateRecord(
                        valid with { ProcessMetadata = metadata }));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidRequest,
                error.Code);
        }

        Assert.Equal(1, valid.ProcessMetadata?.ProcessId);
        Assert.Equal(1L, valid.ProcessMetadata?.ProcessCreationTimeUtcFileTime);
        Assert.Equal("job:owned", valid.ProcessMetadata?.JobReference);
        Assert.Null(valid.TreeExitEvidence);
    }

    [Fact]
    public void Store_contract_rejects_inconsistent_state_artifacts()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running,
            revision: 1);
        SoftwareLaunchLedgerRecord unknown = Record(
            SoftwareLaunchLedgerState.Unknown,
            revision: 1,
            reasonCode: UnknownReason);
        SoftwareLaunchLedgerRecord exited = Record(
            SoftwareLaunchLedgerState.Exited,
            revision: 1,
            treeExitEvidence: TreeExitEvidence());
        SoftwareLaunchLedgerRecord notStarted = Record(
            SoftwareLaunchLedgerState.NotStarted,
            revision: 1,
            noProcessEvidence: NoProcessEvidence());

        SoftwareLaunchLedgerRecord[] storeContractInvalid =
        [
            running with { ReasonCode = "unexpected" },
            unknown with { ReasonCode = null },
            exited with { ReasonCode = "unexpected" },
            notStarted with { ProcessMetadata = ProcessMetadata() },
            notStarted with { UpdatedAtUtc = default }
        ];

        foreach (SoftwareLaunchLedgerRecord record in storeContractInvalid)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(
                    () => SoftwareLaunchLedgerStateMachine.ValidateRecord(record));
            Assert.Equal(SoftwareLaunchLedgerErrorCode.StoreContract, error.Code);
        }

        SoftwareLaunchLedgerRecord[] evidenceInvalid =
        [
            exited with { TreeExitEvidence = null },
            notStarted with { NoProcessEvidence = null }
        ];
        foreach (SoftwareLaunchLedgerRecord record in evidenceInvalid)
        {
            SoftwareLaunchLedgerException error =
                Assert.Throws<SoftwareLaunchLedgerException>(
                    () => SoftwareLaunchLedgerStateMachine.ValidateRecord(record));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                error.Code);
        }
    }

    [Fact]
    public void Equivalent_intent_and_transition_values_are_store_idempotency_inputs()
    {
        SoftwareLaunchLedgerIntent first = Intent();
        SoftwareLaunchLedgerIntent same = Intent();
        SoftwareLaunchLedgerIntent changed = Intent(
            configFingerprint: new string('D', 64));
        var transition = new SoftwareLaunchRunningTransition(
            Guid.Parse("47000000-0000-0000-0000-000000000001"),
            LaunchId,
            0,
            T1,
            ProcessMetadata());
        var sameTransition = new SoftwareLaunchRunningTransition(
            transition.TransitionId,
            transition.LaunchId,
            transition.ExpectedRevision,
            transition.RecordedAtUtc,
            transition.ProcessMetadata);

        Assert.Equal(first, same);
        Assert.NotEqual(first, changed);
        Assert.Equal(transition, sameTransition);
    }

    [Fact]
    public void Duplicate_transition_policy_is_not_faked_by_apply_new()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0);
        SoftwareLaunchProcessMetadata metadata = ProcessMetadata();
        SoftwareLaunchLedgerRecord created =
            SoftwareLaunchLedgerStateMachine.ApplyNew(
                starting,
                new SoftwareLaunchCreatedSuspendedTransition(
                    Guid.Parse("48000000-0000-0000-0000-000000000000"),
                    LaunchId,
                    0,
                    T1,
                    metadata));
        var transition = new SoftwareLaunchRunningTransition(
            Guid.Parse("48000000-0000-0000-0000-000000000001"),
            LaunchId,
            1,
            T2,
            metadata);
        SoftwareLaunchLedgerRecord running =
            SoftwareLaunchLedgerStateMachine.ApplyNew(created, transition);

        SoftwareLaunchLedgerException error =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ApplyNew(running, transition));

        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            error.Code);
    }

    [Fact]
    public void Complete_empty_observation_clears_normal_completion_blocker()
    {
        SoftwareLaunchLedgerBlockerProjection projection =
            SoftwareLaunchLedgerBlockerProjector.Project(Observation());

        Assert.Equal(SoftwareLaunchLedgerActivityState.Clear, projection.State);
        Assert.Empty(projection.Blockers);
        Assert.False(projection.PreventsNormalCompletion);
    }

    [Theory]
    [InlineData(SoftwareLaunchLedgerState.Starting)]
    [InlineData(SoftwareLaunchLedgerState.CreatedSuspended)]
    [InlineData(SoftwareLaunchLedgerState.Running)]
    [InlineData(SoftwareLaunchLedgerState.Unknown)]
    public void Every_nonterminal_state_blocks_normal_completion(
        SoftwareLaunchLedgerState state)
    {
        SoftwareLaunchLedgerRecord record = Record(
            state,
            revision: state == SoftwareLaunchLedgerState.Starting ? 0 : 1,
            reasonCode: state == SoftwareLaunchLedgerState.Unknown
                ? UnknownReason
                : null,
            processMetadata: state == SoftwareLaunchLedgerState.CreatedSuspended
                ? ProcessMetadata()
                : null);

        SoftwareLaunchLedgerBlockerProjection projection =
            SoftwareLaunchLedgerBlockerProjector.Project(
                Observation(record));

        Assert.Equal(SoftwareLaunchLedgerActivityState.Blocked, projection.State);
        Assert.True(projection.PreventsNormalCompletion);
        SoftwareLaunchLedgerActivityBlocker blocker = Assert.Single(projection.Blockers);
        Assert.Equal(LaunchId, blocker.LaunchId);
        Assert.Equal(AssetId, blocker.PackageId);
        Assert.Equal(AssetId, blocker.MediaAssetId);
        Assert.Equal(2, blocker.LaunchOrdinal);
        Assert.Equal(state, blocker.State);
    }

    [Fact]
    public void Incomplete_unreadable_or_invalid_observations_are_unknown_blockers()
    {
        SoftwareLaunchLedgerBlockerProjection[] unknown =
        [
            SoftwareLaunchLedgerBlockerProjector.Project(null),
            SoftwareLaunchLedgerBlockerProjector.Project(
                new SoftwareLaunchLedgerActivityObservation(false, [])),
            SoftwareLaunchLedgerBlockerProjector.Project(
                new SoftwareLaunchLedgerActivityObservation(true, null!)),
            SoftwareLaunchLedgerBlockerProjector.Project(
                new SoftwareLaunchLedgerActivityObservation(true, [null!])),
            SoftwareLaunchLedgerBlockerProjector.Project(
                Observation(Record(
                    SoftwareLaunchLedgerState.Starting,
                    revision: 1))),
            SoftwareLaunchLedgerBlockerProjector.Project(
                Observation(Record(
                    SoftwareLaunchLedgerState.Exited,
                    revision: 1,
                    treeExitEvidence: TreeExitEvidence())))
        ];

        Assert.All(unknown, projection =>
        {
            Assert.Equal(
                SoftwareLaunchLedgerActivityState.Unknown,
                projection.State);
            Assert.True(projection.PreventsNormalCompletion);
            Assert.Empty(projection.Blockers);
        });
    }

    [Fact]
    public void Asset_filter_requires_exact_package_asset_pair_and_filters_rows()
    {
        Guid otherAssetId =
            Guid.Parse("88888888-8888-8888-8888-888888888888");
        SoftwareLaunchLedgerRecord first = Record(
            SoftwareLaunchLedgerState.Running,
            revision: 1);
        SoftwareLaunchLedgerRecord second = Record(
            SoftwareLaunchLedgerState.Starting,
            revision: 0,
            intent: Intent(
                launchId:
                    Guid.Parse("99999999-9999-9999-9999-999999999999"),
                packageId: otherAssetId,
                mediaAssetId: otherAssetId));
        SoftwareLaunchLedgerActivityObservation observation =
            Observation(first, second);

        SoftwareLaunchLedgerBlockerProjection filtered =
            SoftwareLaunchLedgerBlockerProjector.Project(
                observation,
                new SoftwareLaunchLedgerActivityQuery(AssetId, AssetId));
        SoftwareLaunchLedgerBlockerProjection all =
            SoftwareLaunchLedgerBlockerProjector.Project(observation);

        Assert.Equal(
            LaunchId,
            Assert.Single(filtered.Blockers).LaunchId);
        Assert.Equal(2, all.Blockers.Count);

        SoftwareLaunchLedgerActivityQuery[] invalidQueries =
        [
            new(AssetId, null),
            new(null, AssetId),
            new(AssetId, otherAssetId),
            new(Guid.Empty, Guid.Empty)
        ];
        foreach (SoftwareLaunchLedgerActivityQuery query in invalidQueries)
        {
            Assert.Equal(
                SoftwareLaunchLedgerActivityState.Unknown,
                SoftwareLaunchLedgerBlockerProjector.Project(
                    observation,
                    query).State);
        }
    }

    [Fact]
    public void Persisted_starting_running_and_unknown_rows_survive_restart_as_blockers()
    {
        SoftwareLaunchLedgerActivityObservation observation = Observation(
            Record(SoftwareLaunchLedgerState.Starting, revision: 0),
            Record(
                SoftwareLaunchLedgerState.Running,
                revision: 1,
                processMetadata: ProcessMetadata()),
            Record(
                SoftwareLaunchLedgerState.Unknown,
                revision: 2,
                reasonCode: UnknownReason,
                processMetadata: ProcessMetadata()));

        SoftwareLaunchLedgerBlockerProjection projection =
            SoftwareLaunchLedgerBlockerProjector.Project(observation);

        Assert.Equal(SoftwareLaunchLedgerActivityState.Blocked, projection.State);
        Assert.Equal(3, projection.Blockers.Count);
        Assert.All(
            projection.Blockers,
            blocker => Assert.Equal(LaunchId, blocker.LaunchId));
    }

    [Fact]
    public void Store_contract_exposes_durable_start_and_transition_without_process_methods()
    {
        Type store = typeof(ISoftwareLaunchLedgerStore);
        string[] methodNames = store.GetMethods()
            .Concat(typeof(ISoftwareLaunchLedgerReader).GetMethods())
            .Select(method => method.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Contains(nameof(ISoftwareLaunchLedgerReader.FindAsync), methodNames);
        Assert.Contains(nameof(ISoftwareLaunchLedgerReader.ReadNonterminalAsync), methodNames);
        Assert.Contains(nameof(ISoftwareLaunchLedgerStore.RecordStartingAsync), methodNames);
        Assert.Contains(nameof(ISoftwareLaunchLedgerStore.AppendTransitionAsync), methodNames);
        Assert.DoesNotContain(
            methodNames,
            name => name.Contains("StartProcess", StringComparison.Ordinal)
                || name.Contains("Kill", StringComparison.Ordinal)
                || name.Contains("DisposeProcess", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Duplicate_active_launch_id_is_rejected_until_lease_dispose()
    {
        var coordinator = new SoftwareLaunchAdmissionCoordinator(
            new ObservationReader());
        ISoftwareLaunchAdmissionLease first = coordinator.BeginAttempt(
            Intent(),
            CancellationToken.None);

        SoftwareLaunchAdmissionException duplicate =
            Assert.Throws<SoftwareLaunchAdmissionException>(() =>
                coordinator.BeginAttempt(Intent(), CancellationToken.None));

        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.DuplicateLaunch,
            duplicate.Code);
        await first.DisposeAsync();
        ISoftwareLaunchAdmissionLease reused = coordinator.BeginAttempt(
            Intent(),
            CancellationToken.None);
        await reused.DisposeAsync();
    }

    [Fact]
    public async Task Maintenance_seal_joins_active_attempt_and_releases_on_dispose()
    {
        var reader = new ObservationReader();
        var coordinator = new SoftwareLaunchAdmissionCoordinator(reader);
        ISoftwareLaunchAdmissionLease attempt = coordinator.BeginAttempt(
            Intent(),
            CancellationToken.None);

        Task<ISoftwareLaunchMaintenanceLease> sealTask =
            coordinator.SealForMaintenanceAsync(CancellationToken.None);
        Assert.False(sealTask.IsCompleted);
        Assert.Throws<SoftwareLaunchAdmissionException>(() =>
            coordinator.BeginAttempt(Intent(), CancellationToken.None));

        await attempt.DisposeAsync();
        ISoftwareLaunchMaintenanceLease maintenance =
            await sealTask.WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
        Assert.True(maintenance.Observation.IsReady);
        Assert.Equal(1, reader.ReadCount);
        Assert.Throws<SoftwareLaunchAdmissionException>(() =>
            coordinator.BeginAttempt(Intent(), CancellationToken.None));

        await maintenance.DisposeAsync();
        ISoftwareLaunchAdmissionLease afterMaintenance =
            coordinator.BeginAttempt(Intent(), CancellationToken.None);
        await afterMaintenance.DisposeAsync();
    }

    [Fact]
    public async Task Blocked_and_unknown_ledger_never_return_maintenance_lease()
    {
        var reader = new ObservationReader();
        var coordinator = new SoftwareLaunchAdmissionCoordinator(reader);
        reader.Observation = Observation(Record(
            SoftwareLaunchLedgerState.Running,
            revision: 1,
            processMetadata: ProcessMetadata()));

        SoftwareLaunchAdmissionException blocked =
            await Assert.ThrowsAsync<SoftwareLaunchAdmissionException>(() =>
                coordinator.SealForMaintenanceAsync(CancellationToken.None));
        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.LedgerBlocked,
            blocked.Code);
        Assert.NotNull(blocked.Observation);
        Assert.Equal(
            SoftwareLaunchAdmissionState.Blocked,
            blocked.Observation!.State);

        reader.Observation = new SoftwareLaunchLedgerActivityObservation(
            ObservationComplete: false,
            Records: []);
        SoftwareLaunchAdmissionException unknown =
            await Assert.ThrowsAsync<SoftwareLaunchAdmissionException>(() =>
                coordinator.SealForMaintenanceAsync(CancellationToken.None));
        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.LedgerUnknown,
            unknown.Code);
        Assert.NotNull(unknown.Observation);
        Assert.Equal(
            SoftwareLaunchAdmissionState.Unknown,
            unknown.Observation!.State);
        Assert.Equal(
            SoftwareLaunchLedgerActivityState.Unknown,
            unknown.Observation!.Ledger.State);

        ISoftwareLaunchAdmissionLease afterFailures =
            coordinator.BeginAttempt(Intent(), CancellationToken.None);
        await afterFailures.DisposeAsync();
    }

    [Fact]
    public async Task Shutdown_seal_is_idempotent_and_blocks_new_admissions()
    {
        var reader = new ObservationReader();
        var coordinator = new SoftwareLaunchAdmissionCoordinator(reader);

        SoftwareLaunchAdmissionSealObservation first =
            await coordinator.SealForShutdownAsync(CancellationToken.None);
        SoftwareLaunchAdmissionSealObservation second =
            await coordinator.SealForShutdownAsync(CancellationToken.None);

        Assert.True(first.IsReady);
        Assert.True(second.IsReady);
        Assert.Equal(2, reader.ReadCount);
        SoftwareLaunchAdmissionException rejected =
            Assert.Throws<SoftwareLaunchAdmissionException>(() =>
                coordinator.BeginAttempt(Intent(), CancellationToken.None));
        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.Rejected,
            rejected.Code);
    }

    [Fact]
    public async Task Shutdown_stays_sealed_after_cancellation()
    {
        var reader = new ObservationReader();
        var coordinator = new SoftwareLaunchAdmissionCoordinator(reader);
        ISoftwareLaunchAdmissionLease attempt = coordinator.BeginAttempt(
            Intent(),
            CancellationToken.None);
        using var cancellation = new CancellationTokenSource();

        Task<SoftwareLaunchAdmissionSealObservation> shutdown =
            coordinator.SealForShutdownAsync(cancellation.Token);
        cancellation.Cancel();
        TaskCanceledException canceled =
            await Assert.ThrowsAsync<TaskCanceledException>(() => shutdown);
        Assert.True(shutdown.IsCanceled);
        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        await attempt.DisposeAsync();

        SoftwareLaunchAdmissionException rejected =
            Assert.Throws<SoftwareLaunchAdmissionException>(() =>
                coordinator.BeginAttempt(Intent(), CancellationToken.None));
        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.Rejected,
            rejected.Code);
    }

    [Fact]
    public async Task Pre_cancelled_shutdown_still_keeps_admission_sealed()
    {
        var coordinator = new SoftwareLaunchAdmissionCoordinator(
            new ObservationReader());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            coordinator.SealForShutdownAsync(cancellation.Token));

        SoftwareLaunchAdmissionException rejected =
            Assert.Throws<SoftwareLaunchAdmissionException>(() =>
                coordinator.BeginAttempt(Intent(), CancellationToken.None));
        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.Rejected,
            rejected.Code);
    }

    [Fact]
    public async Task Shutdown_preserves_blocked_or_unknown_observation_without_promoting_exit()
    {
        var blockedReader = new ObservationReader
        {
            Observation = Observation(Record(
                SoftwareLaunchLedgerState.Unknown,
                revision: 1,
                reasonCode: UnknownReason))
        };
        var blockedCoordinator =
            new SoftwareLaunchAdmissionCoordinator(blockedReader);

        SoftwareLaunchAdmissionSealObservation blocked =
            await blockedCoordinator.SealForShutdownAsync(
                CancellationToken.None);

        Assert.Equal(SoftwareLaunchAdmissionState.Blocked, blocked.State);
        Assert.Equal(
            SoftwareLaunchLedgerActivityState.Blocked,
            blocked.Ledger.State);
        Assert.Throws<SoftwareLaunchAdmissionException>(() =>
            blockedCoordinator.BeginAttempt(
                Intent(),
                CancellationToken.None));

        var unknownReader = new ObservationReader
        {
            Observation = new SoftwareLaunchLedgerActivityObservation(
                ObservationComplete: false,
                Records: [])
        };
        var unknownCoordinator =
            new SoftwareLaunchAdmissionCoordinator(unknownReader);
        SoftwareLaunchAdmissionSealObservation unknown =
            await unknownCoordinator.SealForShutdownAsync(
                CancellationToken.None);
        Assert.Equal(SoftwareLaunchAdmissionState.Unknown, unknown.State);
        Assert.Equal(
            SoftwareLaunchLedgerActivityState.Unknown,
            unknown.Ledger.State);
        Assert.Throws<SoftwareLaunchAdmissionException>(() =>
            unknownCoordinator.BeginAttempt(
                Intent(),
                CancellationToken.None));
    }

    [Fact]
    public async Task Shutdown_during_maintenance_is_not_accepted_and_retries_after_lease()
    {
        var reader = new ObservationReader();
        var coordinator = new SoftwareLaunchAdmissionCoordinator(reader);
        ISoftwareLaunchMaintenanceLease maintenance =
            await coordinator.SealForMaintenanceAsync(CancellationToken.None);

        SoftwareLaunchAdmissionException alreadySealed =
            await Assert.ThrowsAsync<SoftwareLaunchAdmissionException>(() =>
                coordinator.SealForShutdownAsync(CancellationToken.None));
        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.AlreadySealed,
            alreadySealed.Code);

        await maintenance.DisposeAsync();
        ISoftwareLaunchAdmissionLease interim =
            coordinator.BeginAttempt(Intent(), CancellationToken.None);
        await interim.DisposeAsync();

        SoftwareLaunchAdmissionSealObservation retry =
            await coordinator.SealForShutdownAsync(CancellationToken.None);
        Assert.True(retry.IsReady);
        SoftwareLaunchAdmissionException rejected =
            Assert.Throws<SoftwareLaunchAdmissionException>(() =>
                coordinator.BeginAttempt(Intent(), CancellationToken.None));
        Assert.Equal(
            SoftwareLaunchAdmissionErrorCode.Rejected,
            rejected.Code);
    }

    [Fact]
    public void Admission_gate_accepts_only_reader_shape_not_a_durable_store_claim()
    {
        Type gate = typeof(ISoftwareLaunchAdmissionGate);
        Assert.Contains(
            nameof(ISoftwareLaunchAdmissionGate.BeginAttempt),
            gate.GetMethods().Select(method => method.Name));
        Assert.Contains(
            nameof(ISoftwareLaunchAdmissionGate.SealForMaintenanceAsync),
            gate.GetMethods().Select(method => method.Name));
        Assert.Contains(
            nameof(ISoftwareLaunchAdmissionGate.SealForShutdownAsync),
            gate.GetMethods().Select(method => method.Name));
        Assert.DoesNotContain(
            gate.GetMethods().Select(method => method.Name),
            name => name.Contains("RecordStarting", StringComparison.Ordinal)
                || name.Contains("AppendTransition", StringComparison.Ordinal));
    }

    private static SoftwareLaunchLedgerIntent Intent(
        Guid? launchId = null,
        Guid? packageId = null,
        Guid? mediaAssetId = null,
        Guid? importOperationId = null,
        Guid? publicationId = null,
        int launchOrdinal = 2,
        long metadataVersion = 7,
        long lifecycleVersion = 11,
        string configFingerprint = ConfigFingerprint,
        string importFingerprint = ImportFingerprint,
        string publicationPath = PublicationPath,
        string relativeExecutablePath = PublicationPath + "/bin/app.exe")
    {
        return new SoftwareLaunchLedgerIntent(
            launchId ?? LaunchId,
            packageId ?? AssetId,
            mediaAssetId ?? AssetId,
            importOperationId ?? ImportOperationId,
            publicationId ?? PublicationId,
            launchOrdinal,
            metadataVersion,
            lifecycleVersion,
            configFingerprint,
            importFingerprint,
            publicationPath,
            PayloadSha,
            3,
            relativeExecutablePath,
            42,
            ExecutableSha);
    }

    private static SoftwareLaunchLedgerRecord Record(
        SoftwareLaunchLedgerState state,
        long revision,
        DateTimeOffset? updatedAtUtc = null,
        SoftwareLaunchLedgerIntent? intent = null,
        string? reasonCode = null,
        SoftwareLaunchProcessMetadata? processMetadata = null,
        SoftwareLaunchControlledTreeExitEvidence? treeExitEvidence = null,
        SoftwareLaunchNoProcessCreatedEvidence? noProcessEvidence = null)
    {
        return new SoftwareLaunchLedgerRecord(
            intent ?? Intent(),
            revision,
            state,
            updatedAtUtc ?? T1,
            reasonCode,
            processMetadata,
            treeExitEvidence,
            noProcessEvidence);
    }

    private static SoftwareLaunchLedgerActivityObservation Observation(
        params SoftwareLaunchLedgerRecord[] records) =>
        new(true, Array.AsReadOnly(records));

    private static SoftwareLaunchProcessMetadata ProcessMetadata() =>
        new(1, 1, "job:owned");

    private static SoftwareLaunchControlledTreeExitEvidence TreeExitEvidence() =>
        new(
            Guid.Parse("55555555-5555-5555-5555-555555555555"),
            LaunchId,
            ConfigFingerprint,
            0);

    private static SoftwareLaunchNoProcessCreatedEvidence NoProcessEvidence() =>
        new(
            Guid.Parse("66666666-6666-6666-6666-666666666666"),
            LaunchId,
            ConfigFingerprint,
            SoftwareLaunchNotStartedReason.RejectedBeforeProcessCreation);

    private static void AssertTransitionReceiptRejected(
        SoftwareLaunchLedgerRecord record,
        SoftwareLaunchLedgerTransition transition,
        SoftwareLaunchLedgerIntent intent,
        SoftwareLaunchProcessMetadata? processMetadata)
    {
        SoftwareLaunchLedgerException error =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
                    record,
                    transition,
                    intent,
                    processMetadata));
        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.StoreContract,
            error.Code);
    }

    private static SoftwareLaunchPlan Plan(
        IReadOnlyList<string>? selectedArguments = null,
        string selectedWorkingDirectory = "bin")
    {
        string fileSha = new('D', 64);
        SoftwareLaunchManifestEntry[] manifest =
        [
            new(0, "bin", SoftwareEntryKind.Directory, 0, null),
            new(1, "bin/app.exe", SoftwareEntryKind.File, 1, fileSha),
            new(2, "bin/other.exe", SoftwareEntryKind.File, 1, fileSha),
            new(3, "empty", SoftwareEntryKind.Directory, 0, null)
        ];
        SoftwareTargetPayloadEntry[] targetEntries = manifest
            .Select(entry => new SoftwareTargetPayloadEntry(
                entry.RelativePath,
                entry.Kind,
                entry.Length,
                entry.Sha256))
            .ToArray();
        string payloadSha =
            SoftwareTargetPayloadPlanner.ComputePayloadSha256(targetEntries);
        var snapshot = new SoftwareLaunchCatalogSnapshot(
            AssetId,
            AssetId,
            true,
            7,
            11,
            ImportOperationId,
            PublicationId,
            ImportFingerprint,
            PublicationPath,
            payloadSha,
            3,
            manifest,
            [
                new(0, "bin/app.exe", [], "bin"),
                new(1, "bin/other.exe",
                    selectedArguments ?? ["--other"],
                    selectedWorkingDirectory)
            ]);
        return SoftwareLaunchPlanner.Create(
            snapshot,
            new SoftwareLaunchPlanRequest(
                AssetId,
                AssetId,
                7,
                11,
                1));
    }

    private sealed class ObservationReader : ISoftwareLaunchLedgerReader
    {
        public SoftwareLaunchLedgerActivityObservation Observation { get; set; } =
            new(true, []);

        public SoftwareLaunchLedgerActivityQuery? LastQuery { get; private set; }

        public int ReadCount { get; private set; }

        public Task<SoftwareLaunchLedgerRecord?> FindAsync(
            Guid launchId,
            CancellationToken cancellationToken) =>
            Task.FromResult<SoftwareLaunchLedgerRecord?>(null);

        public Task<SoftwareLaunchLedgerActivityObservation> ReadNonterminalAsync(
            SoftwareLaunchLedgerActivityQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastQuery = query;
            ReadCount++;
            return Task.FromResult(Observation);
        }
    }

    private sealed record CustomTransition(
        Guid TransitionId,
        Guid LaunchId,
        long ExpectedRevision,
        DateTimeOffset RecordedAtUtc)
        : SoftwareLaunchLedgerTransition(
            TransitionId,
            LaunchId,
            ExpectedRevision,
            RecordedAtUtc);
}
