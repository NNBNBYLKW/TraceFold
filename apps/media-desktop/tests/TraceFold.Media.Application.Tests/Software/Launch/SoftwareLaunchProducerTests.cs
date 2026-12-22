using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Launch;

/// <summary>
/// Pure producer orchestration tests. The native and persistence seams are
/// fakes; no process, Job, filesystem, database, Root or Host is touched.
/// </summary>
public sealed class SoftwareLaunchProducerTests
{
    private const string PublicationN = "0123456789ABCDEF0123456789ABCDEF";
    private const string PayloadPath =
        ".tracefold-software-publication-" + PublicationN + "/payload";
    private const string ImportFingerprint =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FileSha =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static readonly Guid LaunchId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AssetId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ImportOperationId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid PublicationId =
        Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
    private static readonly DateTimeOffset RecordedAt =
        new(2026, 10, 30, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Created_ack_enables_exactly_one_native_start_after_admission_and_plan()
    {
        var fixture = new Fixture(arguments: ["", "two words", "\"quoted\"",
            "trailing\\", "caf\u00e9"]);

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Started, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(1, fixture.Native.Creates);
        Assert.Equal(1, fixture.Process.ResumeCalls);
        Assert.Equal(
            ["admission", "host", "catalog", "resolve", "starting",
                "native", "created", "resume", "running"],
            fixture.Events);
        Assert.Equal(
            SoftwareLaunchLedgerState.Running,
            fixture.Ledger.Current!.State);
        Assert.IsType<SoftwareLaunchCreatedSuspendedTransition>(
            fixture.Ledger.Transitions[0]);
        SoftwareLaunchNativeStartRequest nativeRequest =
            Assert.Single(fixture.Native.Requests);
        Assert.Equal(@"C:\TraceFold\software\app.exe",
            nativeRequest.ApplicationPath);
        Assert.Equal(@"C:\TraceFold\software", nativeRequest.WorkingDirectory);
        Assert.Equal(
            ["", "two words", "\"quoted\"", "trailing\\", "caf\u00e9"],
            nativeRequest.Arguments);
        Assert.Equal(fixture.ExpectedIntent, nativeRequest.Intent);
        Assert.NotNull(fixture.AttachedResources);
        Assert.True(fixture.Gate.Lease.Disposed);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Native_create_is_awaited_before_created_suspended_ack_and_resume()
    {
        var fixture = new Fixture();
        var releaseCreate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Native.PauseAfterEntry(releaseCreate.Task);

        Task<SoftwareLaunchProducerResult> starting = fixture.StartAsync(TestContext.Current.CancellationToken);
        await fixture.Native.Entered.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            fixture.Ledger.Current!.State);
        Assert.DoesNotContain("created", fixture.Events);
        Assert.Equal(0, fixture.Process.ResumeCalls);

        releaseCreate.TrySetResult();
        SoftwareLaunchProducerResult result = await starting.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Started, result.Status);
        Assert.Equal(1, fixture.Native.Creates);
        Assert.Equal(1, fixture.Process.ResumeCalls);
        Assert.True(fixture.Events.IndexOf("created")
            < fixture.Events.IndexOf("resume"));
        Assert.True(fixture.Events.IndexOf("resume")
            < fixture.Events.IndexOf("running"));
    }

    [Fact]
    public async Task Pre_cancelled_start_has_no_host_catalog_or_native_side_effect()
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.StartAsync(cancellation.Token));

        Assert.Empty(fixture.Events);
        Assert.Null(fixture.AttachedResources);
        Assert.Equal(0, fixture.Native.Creates);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Existing_durable_start_does_not_create_a_second_native_process()
    {
        var fixture = new Fixture();
        fixture.Ledger.StartingDisposition =
            SoftwareLaunchLedgerWriteDisposition.Idempotent;

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Existing, result.Status);
        Assert.Null(result.Run);
        Assert.Equal(0, fixture.Native.Creates);
        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            fixture.Ledger.Current!.State);
        Assert.True(fixture.HostUse.Disposed);
        Assert.True(fixture.Gate.Lease.Disposed);
    }

    [Fact]
    public async Task Starting_receipt_mismatch_rejects_before_native_side_effect()
    {
        var fixture = new Fixture();
        fixture.Ledger.StartingReceiptOverride = record => record with
        {
            Intent = record.Intent with
            {
                LaunchId =
                    Guid.Parse("66666666-6666-6666-6666-666666666666")
            }
        };

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Status is SoftwareLaunchProducerStatus.Unknown
            or SoftwareLaunchProducerStatus.Blocked);
        Assert.Equal(0, fixture.Native.Creates);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.True(fixture.HostUse.Disposed);
        Assert.True(fixture.Gate.Lease.Disposed);
    }

    [Fact]
    public async Task Existing_starting_same_time_and_lost_response_never_starts_native()
    {
        var fixture = new Fixture();
        fixture.Ledger.SeedCurrent(new SoftwareLaunchLedgerRecord(
            fixture.ExpectedIntent,
            0,
            SoftwareLaunchLedgerState.Starting,
            RecordedAt));
        fixture.Ledger.StartingFailureAfterCommitOnce =
            new InvalidOperationException("starting ack lost");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Status is SoftwareLaunchProducerStatus.Existing
            or SoftwareLaunchProducerStatus.Unknown);
        Assert.Equal(0, fixture.Native.Creates);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.Equal(fixture.ExpectedIntent, fixture.Ledger.Current!.Intent);
        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            fixture.Ledger.Current.State);
        Assert.True(fixture.Gate.Lease.Disposed);
    }

    [Fact]
    public void Native_start_request_copies_the_ordered_argument_vector()
    {
        var fixture = new Fixture();
        var mutable = new List<string>
        {
            "",
            "two words",
            "\"quoted\"",
            "trailing\\",
            "caf\u00e9"
        };
        var request = new SoftwareLaunchNativeStartRequest(
            fixture.ExpectedIntent,
            fixture.HostUse,
            @"C:\TraceFold\software\app.exe",
            mutable,
            @"C:\TraceFold\software");

        mutable[0] = "changed";
        mutable.Clear();

        Assert.Equal(
            ["", "two words", "\"quoted\"", "trailing\\", "caf\u00e9"],
            request.Arguments);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<string>)request.Arguments)[0] = "changed");
    }

    [Fact]
    public async Task NotCreated_uses_not_started_evidence_and_never_has_a_process_owner()
    {
        var fixture = new Fixture();
        fixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.NotCreated,
            null,
            null,
            "software.launch.native_create_failed");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.NotStarted, result.Status);
        Assert.Null(result.Run);
        Assert.Equal(SoftwareLaunchLedgerState.NotStarted,
            fixture.Ledger.Current!.State);
        Assert.Equal(
            SoftwareLaunchNotStartedReason.NativeCreateFailedBeforeProcessCreation,
            fixture.Ledger.Current.NoProcessEvidence!.Reason);
        Assert.Null(fixture.Ledger.Current.ProcessMetadata);
        Assert.True(fixture.HostUse.Disposed);
        Assert.Equal(0, fixture.Process.ResumeCalls);
    }

    [Fact]
    public async Task Unsupported_native_result_is_not_started_without_a_process_owner()
    {
        var fixture = new Fixture();
        fixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.Unsupported,
            null,
            null,
            "software.launch.native_unsupported");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unsupported, result.Status);
        Assert.Null(result.Run);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            fixture.Ledger.Current!.State);
        Assert.Null(fixture.Ledger.Current.ProcessMetadata);
        Assert.True(fixture.HostUse.Disposed);
        Assert.Equal(0, fixture.Process.ResumeCalls);
    }

    [Fact]
    public async Task Resume_failure_keeps_unknown_owner_root_and_same_launch_id()
    {
        var fixture = new Fixture();
        fixture.Process.ResumeFailure = new InvalidOperationException("resume");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(LaunchId, result.Run!.LaunchId);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            fixture.Ledger.Current!.State);
        Assert.Equal(1, fixture.Process.ResumeCalls);
        Assert.Equal(0, fixture.Process.TerminateCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal("software.launch.resume_unknown", result.ErrorCode);
        await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
            () => result.Run!.DisposeAsync().AsTask());
    }

    [Fact]
    public void Created_suspended_is_nonterminal_and_cannot_become_not_started()
    {
        var fixture = new Fixture();
        SoftwareLaunchLedgerRecord starting = new(
            fixture.ExpectedIntent,
            0,
            SoftwareLaunchLedgerState.Starting,
            RecordedAt);
        SoftwareLaunchLedgerRecord created =
            SoftwareLaunchLedgerStateMachine.ApplyNew(
                starting,
                new SoftwareLaunchCreatedSuspendedTransition(
                    Guid.Parse("55555555-5555-5555-5555-555555555555"),
                    fixture.ExpectedIntent.LaunchId,
                    0,
                    RecordedAt.AddSeconds(1),
                    fixture.Process.Metadata));

        Assert.True(
            SoftwareLaunchLedgerStateMachine.IsNonterminal(created.State));
        SoftwareLaunchLedgerException error =
            Assert.Throws<SoftwareLaunchLedgerException>(() =>
                SoftwareLaunchLedgerStateMachine.ApplyNew(
                    created,
                    new SoftwareLaunchNotStartedTransition(
                        Guid.Parse("55555555-5555-5555-5555-555555555556"),
                        fixture.ExpectedIntent.LaunchId,
                        created.Revision,
                        RecordedAt.AddSeconds(2),
                        new SoftwareLaunchNoProcessCreatedEvidence(
                            Guid.Parse("55555555-5555-5555-5555-555555555557"),
                            fixture.ExpectedIntent.LaunchId,
                            fixture.ExpectedIntent.ConfigFingerprint,
                            SoftwareLaunchNotStartedReason
                                .NativeCreateFailedBeforeProcessCreation))));
        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.InvalidTransition,
            error.Code);
    }

    [Fact]
    public async Task Created_suspended_commit_then_throw_resumes_only_after_recovery()
    {
        var fixture = new Fixture();
        fixture.Ledger.FailureAfterCommitState =
            SoftwareLaunchLedgerState.CreatedSuspended;
        fixture.Ledger.FailureAfterCommitOnce =
            new InvalidOperationException("created ack lost");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Started, result.Status);
        Assert.Equal(1, fixture.Native.Creates);
        Assert.Equal(1, fixture.Process.ResumeCalls);
        Assert.Equal(SoftwareLaunchLedgerState.Running,
            fixture.Ledger.Current!.State);
        Assert.True(fixture.Ledger.FindCalls > 0);
    }

    [Fact]
    public async Task Created_suspended_stale_receipt_never_resumes_owner()
    {
        var fixture = new Fixture();
        fixture.Ledger.ReceiptOverrides[
            SoftwareLaunchLedgerState.CreatedSuspended] = record => record with
            {
                ProcessMetadata = record.ProcessMetadata! with
                {
                    ProcessCreationTimeUtcFileTime = 999
                }
            };

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.Equal(1, fixture.Process.TerminateCalls);
        Assert.Equal(1, fixture.Process.WaitCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            fixture.Ledger.Current!.State);

    }

    [Fact]
    public async Task Created_metadata_mismatch_never_resumes_and_keeps_same_owner()
    {
        var fixture = new Fixture();
        SoftwareLaunchProcessMetadata nativeMetadata =
            fixture.Process.Metadata with
            {
                ProcessCreationTimeUtcFileTime = 999
            };
        fixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.CreatedSuspended,
            nativeMetadata,
            fixture.Process);
        fixture.Process.TerminateObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.Equal(1, fixture.Process.TerminateCalls);
        Assert.Equal(1, fixture.Process.WaitCalls);
        Assert.DoesNotContain(
            fixture.Ledger.Transitions,
            transition => transition
                is SoftwareLaunchCreatedSuspendedTransition);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            fixture.Ledger.Current!.State);
        Assert.NotEqual(nativeMetadata,
            fixture.Ledger.Current.ProcessMetadata);
        Assert.Equal(fixture.Process.Metadata,
            fixture.Ledger.Current.ProcessMetadata);

        SoftwareLaunchLedgerRecord completed =
            await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Exited, completed.State);
        Assert.Equal(fixture.Process.Metadata, completed.ProcessMetadata);
        Assert.True(fixture.Process.Disposed);
        Assert.True(fixture.HostUse.Disposed);

        var missingMetadataFixture = new Fixture();
        missingMetadataFixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.CreatedSuspended,
            null,
            missingMetadataFixture.Process);
        missingMetadataFixture.Process.TerminateObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            missingMetadataFixture.ExitEvidence);

        SoftwareLaunchProducerResult missingMetadataResult =
            await missingMetadataFixture.StartAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SoftwareLaunchProducerStatus.Unknown,
            missingMetadataResult.Status);
        Assert.NotNull(missingMetadataResult.Run);
        Assert.Equal(0, missingMetadataFixture.Process.ResumeCalls);
        Assert.Equal(1, missingMetadataFixture.Process.TerminateCalls);
        Assert.DoesNotContain(
            missingMetadataFixture.Ledger.Transitions,
            transition => transition
                is SoftwareLaunchCreatedSuspendedTransition);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            missingMetadataFixture.Ledger.Current!.State);
        Assert.Equal(missingMetadataFixture.Process.Metadata,
            missingMetadataFixture.Ledger.Current.ProcessMetadata);

        SoftwareLaunchLedgerRecord missingMetadataCompleted =
            await missingMetadataResult.Run.WaitForExitAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SoftwareLaunchLedgerState.Exited,
            missingMetadataCompleted.State);
        Assert.Equal(missingMetadataFixture.Process.Metadata,
            missingMetadataCompleted.ProcessMetadata);
        Assert.True(missingMetadataFixture.Process.Disposed);
        Assert.True(missingMetadataFixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Created_suspended_ack_failure_keeps_owner_and_returns_unknown()
    {
        var fixture = new Fixture();
        fixture.Ledger.FailureAlwaysState =
            SoftwareLaunchLedgerState.CreatedSuspended;
        fixture.Ledger.FailureAlways =
            new InvalidOperationException("created acknowledgement");
        fixture.Process.TerminateObservation = new(
            SoftwareLaunchTreeExitKnowledge.Unknown,
            null,
            "software.launch.terminate_unknown");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(LaunchId, result.Run!.LaunchId);
        Assert.Equal(
            SoftwareLaunchLedgerState.Unknown,
            fixture.Ledger.Current!.State);
        Assert.Equal(
            fixture.Process.Metadata,
            fixture.Ledger.Current.ProcessMetadata);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.Equal(1, fixture.Process.TerminateCalls);
        Assert.Equal(1, fixture.Process.WaitCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal(
            "software.launch.created_suspended_ack_unknown",
            result.ErrorCode);
        await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
            () => result.Run!.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task Null_durable_metadata_exit_closes_bound_owner_and_children()
    {
        var fixture = new Fixture();
        var retained = new FakeAcknowledgedResource(fixture.Events)
        {
            AcknowledgeDispose = true
        };
        fixture.Process.TerminateObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);
        fixture.Ledger.TransitionFailureAlways =
            new SoftwareImportException(
                SoftwareImportCode.CleanupUnknown,
                SoftwareImportPhase.Commit,
                SoftwareImportCommitKnowledge.Confirmed,
                new InvalidOperationException(
                    "created and unknown acknowledgements lost"),
                retainedResource: retained);

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.Equal(1, fixture.Process.TerminateCalls);
        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            fixture.Ledger.Current!.State);
        Assert.Null(fixture.Ledger.Current.ProcessMetadata);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.False(retained.Disposed);

        fixture.Ledger.TransitionFailureAlways = null;

        SoftwareLaunchLedgerRecord completed =
            await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Exited, completed.State);
        Assert.Null(completed.ProcessMetadata);
        Assert.True(fixture.Process.Disposed);
        Assert.True(retained.Disposed);
        Assert.True(retained.SoftwarePublicationCloseConfirmed);
        Assert.True(fixture.HostUse.Disposed);
        int processClose = fixture.Events.IndexOf("process-dispose");
        int childClose = fixture.Events.IndexOf("retained-dispose");
        int parentClose = fixture.Events.IndexOf("host-dispose");
        Assert.True(processClose < childClose);
        Assert.True(childClose < parentClose);

        var unknownFixture = new Fixture();
        var unknownRetained = new FakeAcknowledgedResource(unknownFixture.Events)
        {
            AcknowledgeDispose = true
        };
        unknownFixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.Unknown,
            null,
            unknownFixture.Process,
            "software.launch.create_unknown",
            RetainedResource: unknownRetained);
        unknownFixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            unknownFixture.ExitEvidence);
        unknownFixture.Ledger.TransitionFailureAlways =
            new InvalidOperationException(
                "unknown append fixture failure");

        SoftwareLaunchProducerResult unknownResult =
            await unknownFixture.StartAsync(
                TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, unknownResult.Status);
        Assert.NotNull(unknownResult.Run);
        SoftwareLaunchLedgerRecord starting =
            unknownFixture.Ledger.Current!;
        Assert.Equal(SoftwareLaunchLedgerState.Starting, starting.State);
        Assert.Equal(0, starting.Revision);
        Assert.Equal(unknownFixture.ExpectedIntent, starting.Intent);
        Assert.Null(starting.ProcessMetadata);
        Assert.Empty(unknownFixture.Ledger.Transitions);
        Assert.Equal(2, unknownFixture.Ledger.AppendCalls);
        Assert.Equal(0, unknownFixture.Process.ResumeCalls);
        Assert.Equal(0, unknownFixture.Process.TerminateCalls);
        Assert.False(unknownFixture.Process.Disposed);
        Assert.False(unknownRetained.Disposed);
        Assert.False(unknownFixture.HostUse.Disposed);

        unknownFixture.Ledger.TransitionFailureAlways = null;
        var unknownTransition = new SoftwareLaunchUnknownTransition(
            Guid.Parse("77777777-7777-7777-7777-777777777777"),
            starting.Intent.LaunchId,
            starting.Revision,
            starting.UpdatedAtUtc,
            "software.launch.create_unknown",
            ProcessMetadata: null);
        ISoftwareLaunchLedgerStore publicStore = unknownFixture.Ledger;
        SoftwareLaunchLedgerWriteResult unknownWrite =
            await publicStore.AppendTransitionAsync(
                unknownTransition,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            SoftwareLaunchLedgerWriteDisposition.Transitioned,
            unknownWrite.Disposition);
        SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
            unknownWrite.Record,
            unknownTransition,
            starting.Intent);
        SoftwareLaunchLedgerRecord unknownRecord = unknownWrite.Record;
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            unknownRecord.State);
        Assert.Equal(1, unknownRecord.Revision);
        Assert.Equal(starting.Intent, unknownRecord.Intent);
        Assert.Equal("software.launch.create_unknown",
            unknownRecord.ReasonCode);
        Assert.Null(unknownRecord.ProcessMetadata);
        Assert.Equal(starting.UpdatedAtUtc, unknownRecord.UpdatedAtUtc);
        Assert.Same(unknownTransition,
            Assert.Single(unknownFixture.Ledger.Transitions));

        SoftwareLaunchLedgerRecord? found =
            await publicStore.FindAsync(
                starting.Intent.LaunchId,
                TestContext.Current.CancellationToken);
        Assert.Equal(unknownRecord, found);

        SoftwareLaunchLedgerRecord unknownCompleted =
            await unknownResult.Run.WaitForExitAsync(
                TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchLedgerState.Exited, unknownCompleted.State);
        Assert.Null(unknownCompleted.ProcessMetadata);
        Assert.True(unknownFixture.Process.Disposed);
        Assert.True(unknownRetained.Disposed);
        Assert.True(unknownRetained.SoftwarePublicationCloseConfirmed);
        Assert.True(unknownFixture.HostUse.Disposed);
        int unknownProcessClose =
            unknownFixture.Events.IndexOf("process-dispose");
        int unknownChildClose =
            unknownFixture.Events.IndexOf("retained-dispose");
        int unknownParentClose =
            unknownFixture.Events.IndexOf("host-dispose");
        Assert.True(unknownProcessClose < unknownChildClose);
        Assert.True(unknownChildClose < unknownParentClose);
    }

    [Fact]
    public async Task Missing_actual_owner_does_not_accept_nonnull_history_fallback()
    {
        var fixture = new Fixture();
        fixture.Process.Metadata = null!;
        fixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.CreatedSuspended,
            null,
            fixture.Process);
        fixture.Process.TerminateObservation = new(
            SoftwareLaunchTreeExitKnowledge.Unknown,
            null,
            "software.launch.terminate_unknown");
        var untrustedHistory = new SoftwareLaunchProcessMetadata(
            777, 888, "job:untrusted-history");
        fixture.Ledger.ReceiptOverrides[
            SoftwareLaunchLedgerState.Unknown] = record => record with
            {
                ProcessMetadata = untrustedHistory
            };

        SoftwareLaunchProducerResult result =
            await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Null(fixture.Ledger.Current!.ProcessMetadata);
        Assert.DoesNotContain(
            fixture.Ledger.Transitions
                .OfType<SoftwareLaunchUnknownTransition>(),
            transition => transition.ProcessMetadata == untrustedHistory);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.Equal(1, fixture.Process.TerminateCalls);

        SoftwareLaunchProducerException error =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(
                    TestContext.Current.CancellationToken));

        Assert.Equal("software.launch.run_actual_owner_unknown", error.Code);
        Assert.NotNull(error.RetainedResource);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Typed_ledger_close_failure_retains_same_holder_and_primary()
    {
        var fixture = new Fixture();
        var retained = new FakeAsyncDisposable();
        var primary = new InvalidOperationException("ledger close");
        var ledgerFailure = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Commit,
            SoftwareImportCommitKnowledge.Confirmed,
            primary,
            retainedResource: retained);
        fixture.Ledger.FailureAlwaysState =
            SoftwareLaunchLedgerState.CreatedSuspended;
        fixture.Ledger.FailureAlways = ledgerFailure;

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        AssertExceptionPresent(ledgerFailure, result.PrimaryFailure);
        Assert.False(retained.Disposed);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Unknown_fallback_failure_keeps_the_same_retained_holder()
    {
        var fixture = new Fixture();
        var retained = new FakeAsyncDisposable();
        var primary = new InvalidOperationException("ledger close");
        var ledgerFailure = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Commit,
            SoftwareImportCommitKnowledge.Confirmed,
            primary,
            retainedResource: retained);
        fixture.Ledger.TransitionFailureAlways = ledgerFailure;

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        AssertExceptionPresent(ledgerFailure, result.PrimaryFailure);
        Assert.False(retained.Disposed);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Running_commit_then_throw_recovers_durable_running_owner()
    {
        var fixture = new Fixture();
        fixture.Ledger.FailureAfterCommitState =
            SoftwareLaunchLedgerState.Running;
        fixture.Ledger.FailureAfterCommitOnce =
            new InvalidOperationException("running ack lost");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Started, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(SoftwareLaunchLedgerState.Running,
            fixture.Ledger.Current!.State);
        Assert.Equal(1, fixture.Process.ResumeCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Running_stale_receipt_is_ignored_and_exact_find_recovers()
    {
        var fixture = new Fixture();
        fixture.Ledger.ReceiptOverrides[
            SoftwareLaunchLedgerState.Running] = record => record with
            {
                ProcessMetadata = record.ProcessMetadata! with
                {
                    ProcessCreationTimeUtcFileTime = 999
                }
            };

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Started, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(1, fixture.Process.ResumeCalls);
        Assert.Equal(0, fixture.Process.TerminateCalls);
        Assert.True(fixture.Ledger.FindCalls > 0);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal(SoftwareLaunchLedgerState.Running,
            fixture.Ledger.Current!.State);
    }

    [Fact]
    public async Task Running_ack_failure_keeps_same_owner_after_resume()
    {
        var fixture = new Fixture();
        fixture.Ledger.FailureAlwaysState =
            SoftwareLaunchLedgerState.Running;
        fixture.Ledger.FailureAlways =
            new InvalidOperationException("running ack failed");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(1, fixture.Process.ResumeCalls);
        Assert.Equal(0, fixture.Process.TerminateCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            fixture.Ledger.Current!.State);

    }

    [Fact]
    public async Task Child_close_failure_never_releases_parent_host_first()
    {
        var fixture = new Fixture();
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);
        fixture.Process.DisposeFailure = new InvalidOperationException(
            "process handle close");

        await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
            () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, fixture.Process.DisposeCalls);
        Assert.Equal(0, fixture.HostUse.DisposeCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.Process.SoftwarePublicationCloseConfirmed);
        Assert.False(fixture.HostUse.Disposed);
        SoftwareLaunchLedgerRecord retried =
            await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchLedgerState.Exited, retried.State);
        Assert.Equal(2, fixture.Process.DisposeCalls);
        Assert.Equal(1, fixture.HostUse.DisposeCalls);
        Assert.True(fixture.Process.Disposed);
        Assert.True(fixture.Process.SoftwarePublicationCloseConfirmed);
        Assert.True(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Child_dispose_without_explicit_ack_does_not_release_host()
    {
        var fixture = new Fixture();
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);
        fixture.Process.SuppressCloseConfirmation = true;

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));
        SoftwareLaunchProducerException repeated =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, fixture.Process.DisposeCalls);
        Assert.Equal(0, fixture.HostUse.DisposeCalls);
        Assert.True(fixture.Process.Disposed);
        Assert.False(fixture.Process.SoftwarePublicationCloseConfirmed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal("software.launch.run_cleanup_unknown", first.Code);
        Assert.Equal("software.launch.run_cleanup_unknown", repeated.Code);
    }

    [Fact]
    public async Task Exited_append_failure_retries_same_transition_and_retains_owner()
    {
        var fixture = new Fixture();
        var retained = new FakeAcknowledgedResource(fixture.Events)
        {
            AcknowledgeDispose = true
        };
        var ledgerFailure = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Commit,
            SoftwareImportCommitKnowledge.Confirmed,
            new InvalidOperationException("exited close"),
            retainedResource: retained);
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Ledger.TransitionFailureOnce = ledgerFailure;
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);

        SoftwareLaunchLedgerRecord current =
            await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Exited, current.State);
        Assert.True(fixture.Ledger.FindCalls > 0);
        Assert.True(retained.Disposed);
        Assert.True(retained.SoftwarePublicationCloseConfirmed);
        Assert.True(fixture.Process.Disposed);
        Assert.True(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Repeated_cleanup_unknown_never_washes_same_owner_success()
    {
        var fixture = new Fixture();
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);
        fixture.Process.DisposeFailure =
            new InvalidOperationException("process close unknown");
        fixture.Process.DisposeFailureAlways = true;

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));
        SoftwareLaunchProducerException repeated =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));

        Assert.Equal("software.launch.run_cleanup_unknown", first.Code);
        Assert.Equal("software.launch.run_cleanup_unknown", repeated.Code);
        Assert.True(fixture.Process.DisposeCalls >= 1);
        Assert.Equal(0, fixture.HostUse.DisposeCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.Process.SoftwarePublicationCloseConfirmed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal(SoftwareLaunchLedgerState.Exited,
            fixture.Ledger.Current!.State);
    }

    [Fact]
    public async Task Typed_child_ack_and_parent_close_follow_durable_exit()
    {
        var fixture = new Fixture();
        var retained = new FakeAcknowledgedResource(fixture.Events)
        {
            AcknowledgeDispose = true
        };
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);
        fixture.Ledger.FailureAfterCommitState =
            SoftwareLaunchLedgerState.Exited;
        fixture.Ledger.FailureAfterCommitOnce =
            new SoftwareImportException(
                SoftwareImportCode.CleanupUnknown,
                SoftwareImportPhase.Commit,
                SoftwareImportCommitKnowledge.Confirmed,
                new InvalidOperationException("exited ack lost"),
                retainedResource: retained);

        SoftwareLaunchLedgerRecord current =
            await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Exited, current.State);
        Assert.True(retained.Disposed);
        Assert.True(retained.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.True(fixture.Process.Disposed);
        Assert.True(fixture.HostUse.Disposed);
        int processClose = fixture.Events.IndexOf("process-dispose");
        int childClose = fixture.Events.IndexOf("retained-dispose");
        int parentClose = fixture.Events.IndexOf("host-dispose");
        Assert.True(processClose < childClose);
        Assert.True(childClose < parentClose);
    }

    [Fact]
    public async Task Retained_child_without_ack_blocks_parent_on_repeated_exit()
    {
        var fixture = new Fixture();
        var retained = new FakeAcknowledgedResource(fixture.Events)
        {
            AcknowledgeDispose = false
        };
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);
        fixture.Ledger.FailureAfterCommitState =
            SoftwareLaunchLedgerState.Exited;
        fixture.Ledger.FailureAfterCommitOnce =
            new SoftwareImportException(
                SoftwareImportCode.CleanupUnknown,
                SoftwareImportPhase.Commit,
                SoftwareImportCommitKnowledge.Confirmed,
                new InvalidOperationException("exited ack lost"),
                retainedResource: retained);

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));
        SoftwareLaunchProducerException repeated =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));

        Assert.Equal("software.launch.run_cleanup_unknown", first.Code);
        Assert.Equal("software.launch.run_cleanup_unknown", repeated.Code);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.True(retained.Disposed);
        Assert.False(retained.SoftwarePublicationCloseConfirmed);
        Assert.Equal(0, fixture.HostUse.DisposeCalls);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Late_retained_owner_must_close_before_failed_parent_retry()
    {
        var fixture = new Fixture();
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);
        fixture.HostUse.DisposeFailure =
            new InvalidOperationException("parent close failed");

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));
        Assert.Equal("software.launch.parent_cleanup_unknown", first.Code);
        Assert.True(fixture.Process.Disposed);
        Assert.Equal(1, fixture.HostUse.DisposeCalls);
        Assert.False(fixture.HostUse.Disposed);

        var retained = new FakeAcknowledgedResource(fixture.Events)
        {
            AcknowledgeDispose = false
        };
        fixture.Ledger.FindFailureOnce = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Commit,
            SoftwareImportCommitKnowledge.Confirmed,
            new InvalidOperationException("late retained DB owner"),
            retainedResource: retained);

        SoftwareLaunchProducerException badFind =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));

        Assert.Equal("software.launch.run_current_unknown", badFind.Code);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.False(retained.Disposed);
        Assert.Equal(1, fixture.HostUse.DisposeCalls);
        Assert.False(fixture.HostUse.Disposed);

        SoftwareLaunchProducerException cleanupUnknown =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));
        SoftwareLaunchProducerException repeated =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));

        Assert.Equal("software.launch.run_cleanup_unknown", cleanupUnknown.Code);
        Assert.Equal("software.launch.run_cleanup_unknown", repeated.Code);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.True(retained.Disposed);
        Assert.False(retained.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, fixture.HostUse.DisposeCalls);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Bad_exit_head_never_appends_or_releases_and_consistent_head_resumes()
    {
        Func<SoftwareLaunchLedgerRecord, SoftwareLaunchLedgerRecord>[]
            replacements =
        [
            running => running with
            {
                Revision = running.Revision + 1,
                State = SoftwareLaunchLedgerState.Exited,
                UpdatedAtUtc = RecordedAt,
                ProcessMetadata = new SoftwareLaunchProcessMetadata(
                    999, 999, "job:replacement"),
                TreeExitEvidence = ExitEvidenceFor(running)
            },
            running => running with
            {
                Revision = running.Revision + 1,
                State = SoftwareLaunchLedgerState.Exited,
                UpdatedAtUtc = RecordedAt,
                ProcessMetadata = null,
                TreeExitEvidence = ExitEvidenceFor(running)
            },
            running => running with
            {
                Revision = running.Revision - 1,
                State = SoftwareLaunchLedgerState.Exited,
                UpdatedAtUtc = RecordedAt,
                ProcessMetadata = running.ProcessMetadata,
                TreeExitEvidence = ExitEvidenceFor(running)
            },
            running => running with
            {
                Revision = running.Revision + 1,
                State = SoftwareLaunchLedgerState.Exited,
                UpdatedAtUtc = RecordedAt.AddSeconds(1),
                ProcessMetadata = running.ProcessMetadata,
                TreeExitEvidence = ExitEvidenceFor(running)
            },
            running => running with
            {
                Revision = running.Revision + 1,
                State = SoftwareLaunchLedgerState.Exited,
                UpdatedAtUtc = RecordedAt,
                ProcessMetadata = running.ProcessMetadata,
                TreeExitEvidence = ExitEvidenceFor(running) with
                {
                    EvidenceId =
                        Guid.Parse("44444444-4444-4444-4444-444444444446")
                }
            },
            running => running with
            {
                Revision = running.Revision + 1,
                State = SoftwareLaunchLedgerState.Unknown,
                UpdatedAtUtc = RecordedAt,
                ReasonCode = "process.create_unknown",
                ProcessMetadata = running.ProcessMetadata,
                TreeExitEvidence = null
            }
        ];

        foreach (Func<SoftwareLaunchLedgerRecord,
            SoftwareLaunchLedgerRecord> replace in replacements)
        {
            var fixture = new Fixture();
            SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
            fixture.Process.WaitObservation = new(
                SoftwareLaunchTreeExitKnowledge.Exited,
                fixture.ExitEvidence);
            fixture.Ledger.FailureAlwaysState =
                SoftwareLaunchLedgerState.Exited;
            fixture.Ledger.FailureAlways =
                new InvalidOperationException("exited ack unknown");

            SoftwareLaunchProducerException first =
                await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                    () => result.Run!.WaitForExitAsync(
                        TestContext.Current.CancellationToken));
            Assert.Equal("software.launch.exited_ack_unknown", first.Code);
            fixture.Ledger.FailureAlwaysState = null;
            fixture.Ledger.FailureAlways = null;
            int appendsBeforeBadHead = fixture.Ledger.AppendCalls;
            SoftwareLaunchLedgerRecord wrong =
                replace(fixture.Ledger.Current!);
            fixture.Ledger.FindRecordOverride = wrong;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Assert.ThrowsAnyAsync<Exception>(
                    () => result.Run!.WaitForExitAsync(
                        TestContext.Current.CancellationToken));
                Assert.Equal(0, fixture.Process.DisposeCalls);
                Assert.Equal(0, fixture.HostUse.DisposeCalls);
                Assert.False(fixture.Process.Disposed);
                Assert.False(fixture.HostUse.Disposed);
                Assert.Equal(appendsBeforeBadHead,
                    fixture.Ledger.AppendCalls);
            }

            fixture.Ledger.FindRecordOverride =
                fixture.Ledger.Current!;
            SoftwareLaunchLedgerRecord completed =
                await result.Run!.WaitForExitAsync(
                    TestContext.Current.CancellationToken);
            Assert.Equal(SoftwareLaunchLedgerState.Exited, completed.State);
            Assert.True(fixture.Process.Disposed);
            Assert.True(fixture.HostUse.Disposed);
        }
    }

    [Fact]
    public async Task Tree_exit_unknown_keeps_resources_and_nonterminal_state()
    {
        var fixture = new Fixture();
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Unknown,
            null,
            "software.launch.tree_exit_unknown");

        SoftwareLaunchLedgerRecord current =
            await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Unknown, current.State);
        Assert.Equal(LaunchId, current.Intent.LaunchId);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal(1, fixture.Process.WaitCalls);
        Assert.Equal(0, fixture.Process.TerminateCalls);
        await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
            () => result.Run!.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task Explicit_tree_exit_evidence_exits_and_releases_process_then_root()
    {
        var fixture = new Fixture();
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            fixture.ExitEvidence);

        SoftwareLaunchLedgerRecord current =
            await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Exited, current.State);
        Assert.NotNull(current.TreeExitEvidence);
        Assert.True(fixture.Process.Disposed);
        Assert.True(fixture.HostUse.Disposed);
        int processClose = fixture.Events.IndexOf("process-dispose");
        int parentClose = fixture.Events.IndexOf("host-dispose");
        Assert.True(processClose >= 0);
        Assert.True(processClose < parentClose);
        await result.Run!.DisposeAsync();
    }

    [Fact]
    public async Task Bare_exited_status_without_tree_evidence_is_not_terminal()
    {
        var fixture = new Fixture();
        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            null,
            "software.launch.tree_exit_evidence_missing");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken));

        Assert.Equal(
            SoftwareLaunchLedgerState.Running,
            fixture.Ledger.Current!.State);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
    }

    [Fact]
    public async Task Stale_exited_receipt_is_ignored_and_exact_find_recovers()
    {
        Func<Fixture, SoftwareLaunchLedgerRecord>[] wrongReceipts =
        [
            fixture => new SoftwareLaunchLedgerRecord(
                fixture.ExpectedIntent with
                {
                    LaunchId = Guid.Parse("66666666-6666-6666-6666-666666666666")
                },
                2,
                SoftwareLaunchLedgerState.Exited,
                RecordedAt.AddSeconds(2),
                TreeExitEvidence: fixture.ExitEvidence),
            fixture => new SoftwareLaunchLedgerRecord(
                fixture.ExpectedIntent with
                {
                    ConfigFingerprint = new string('E', 64)
                },
                2,
                SoftwareLaunchLedgerState.Exited,
                RecordedAt.AddSeconds(2),
                TreeExitEvidence: fixture.ExitEvidence),
            fixture => fixture.Ledger.Current! with
            {
                State = SoftwareLaunchLedgerState.Running
            },
            fixture => fixture.Ledger.Current! with
            {
                Revision = fixture.Ledger.Current!.Revision + 1
            },
            fixture => fixture.Ledger.Current! with
            {
                ProcessMetadata = fixture.Ledger.Current!.ProcessMetadata! with
                {
                    ProcessCreationTimeUtcFileTime = 999
                }
            }
        ];

        foreach (Func<Fixture, SoftwareLaunchLedgerRecord> wrongReceipt in wrongReceipts)
        {
            var fixture = new Fixture();
            SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);
            fixture.Ledger.ExitedReceiptOverride = wrongReceipt(fixture);
            fixture.Process.WaitObservation = new(
                SoftwareLaunchTreeExitKnowledge.Exited,
                fixture.ExitEvidence);

            SoftwareLaunchLedgerRecord current =
                await result.Run!.WaitForExitAsync(TestContext.Current.CancellationToken);

            Assert.Equal(SoftwareLaunchLedgerState.Exited, current.State);
            Assert.True(fixture.Ledger.FindCalls > 0);
            Assert.True(fixture.Process.Disposed);
            Assert.True(fixture.HostUse.Disposed);
        }
    }

    [Fact]
    public async Task Unknown_create_without_process_has_no_restart_run()
    {
        var fixture = new Fixture();
        fixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.Unknown,
            null,
            null,
            "software.launch.create_unknown");

        SoftwareLaunchProducerResult first = await fixture.StartAsync(TestContext.Current.CancellationToken);
        fixture.Ledger.StartingDisposition =
            SoftwareLaunchLedgerWriteDisposition.Idempotent;
        SoftwareLaunchProducerResult second = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, first.Status);
        Assert.Null(first.Run);
        Assert.Equal(SoftwareLaunchProducerStatus.Existing, second.Status);
        Assert.Equal(1, fixture.Native.Creates);
        Assert.Equal(LaunchId, fixture.Ledger.Current!.Intent.LaunchId);
    }

    [Fact]
    public async Task Unknown_create_with_process_never_resumes_and_retains_owner()
    {
        var fixture = new Fixture();
        fixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.Unknown,
            fixture.Process.Metadata,
            fixture.Process,
            "software.launch.create_unknown");

        SoftwareLaunchProducerResult result = await fixture.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Run);
        Assert.Equal(1, fixture.Native.Creates);
        Assert.Equal(0, fixture.Process.ResumeCalls);
        Assert.Equal(0, fixture.Process.TerminateCalls);
        Assert.False(fixture.Process.Disposed);
        Assert.False(fixture.HostUse.Disposed);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            fixture.Ledger.Current!.State);

        var missingDtoFixture = new Fixture();
        missingDtoFixture.Native.Result = new(
            SoftwareLaunchNativeCreationKnowledge.Unknown,
            null,
            missingDtoFixture.Process,
            "software.launch.create_unknown");
        missingDtoFixture.Process.WaitObservation = new(
            SoftwareLaunchTreeExitKnowledge.Exited,
            missingDtoFixture.ExitEvidence);

        SoftwareLaunchProducerResult missingDtoResult =
            await missingDtoFixture.StartAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SoftwareLaunchProducerStatus.Unknown,
            missingDtoResult.Status);
        Assert.NotNull(missingDtoResult.Run);
        Assert.Equal(1, missingDtoFixture.Native.Creates);
        Assert.Equal(0, missingDtoFixture.Process.ResumeCalls);
        Assert.Equal(0, missingDtoFixture.Process.TerminateCalls);
        Assert.Equal(SoftwareLaunchLedgerState.Unknown,
            missingDtoFixture.Ledger.Current!.State);
        Assert.Equal(missingDtoFixture.Process.Metadata,
            missingDtoFixture.Ledger.Current.ProcessMetadata);

        SoftwareLaunchLedgerRecord missingDtoCompleted =
            await missingDtoResult.Run.WaitForExitAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SoftwareLaunchLedgerState.Exited,
            missingDtoCompleted.State);
        Assert.Equal(missingDtoFixture.Process.Metadata,
            missingDtoCompleted.ProcessMetadata);
        Assert.True(missingDtoFixture.Process.Disposed);
        Assert.True(missingDtoFixture.HostUse.Disposed);
    }

    private sealed class Fixture
    {
        public Fixture(IReadOnlyList<string>? arguments = null)
        {
            var snapshot = CreateSnapshot(arguments);
            Request = new SoftwareLaunchProducerRequest(
                LaunchId,
                AssetId,
                AssetId,
                7,
                11,
                0);
            ExpectedPlan = SoftwareLaunchPlanner.Create(
                snapshot,
                Request.ToPlanRequest());
            ExpectedIntent = SoftwareLaunchLedgerIntent.FromPlan(
                LaunchId,
                ExpectedPlan);
            Catalog = new FakeCatalog(snapshot, Events);
            Gate = new FakeStartupGate(Events);
            HostUse = new FakeHostUse(Events);
            Hosts = new FakeHostFactory(HostUse, Events);
            Ledger = new FakeLedger(ExpectedIntent, Events);
            Process = new FakeSuspendedProcess(Events);
            Native = new FakeNativeFactory(Events);
            ExitEvidence = new(
                Guid.Parse("44444444-4444-4444-4444-444444444444"),
                LaunchId,
                ExpectedIntent.ConfigFingerprint);
            Native.Result = new(
                SoftwareLaunchNativeCreationKnowledge.CreatedSuspended,
                Process.Metadata,
                Process);
            Producer = new SoftwareLaunchProducer(
                Catalog,
                Gate,
                Hosts,
                Ledger,
                Native,
                new FixedTimeProvider());
        }

        public List<string> Events { get; } = [];
        public SoftwareLaunchProducerRequest Request { get; }
        public SoftwareLaunchPlan ExpectedPlan { get; }
        public SoftwareLaunchLedgerIntent ExpectedIntent { get; }
        public SoftwareLaunchControlledTreeExitEvidence ExitEvidence { get; }
        public FakeCatalog Catalog { get; }
        public FakeStartupGate Gate { get; }
        public FakeHostFactory Hosts { get; }
        public FakeHostUse HostUse { get; }
        public ISoftwareLaunchOwnedResources? AttachedResources =>
            Hosts.AttachedResources;
        public FakeLedger Ledger { get; set; }
        public FakeSuspendedProcess Process { get; }
        public FakeNativeFactory Native { get; }
        public SoftwareLaunchProducer Producer { get; }
        public FakeRootLease Root { get; } = new();

        public Task<SoftwareLaunchProducerResult> StartAsync(
            CancellationToken cancellationToken = default) =>
            Producer.StartAsync(Root, Request, cancellationToken);

    }

    private static SoftwareLaunchCatalogSnapshot CreateSnapshot(
        IReadOnlyList<string>? arguments)
    {
        SoftwareLaunchManifestEntry[] manifest =
        [
            new(0, "bin", SoftwareEntryKind.Directory, 0, null),
            new(1, "bin/app.exe", SoftwareEntryKind.File, 1, FileSha)
        ];
        string payloadSha = SoftwareTargetPayloadPlanner.ComputePayloadSha256(
            manifest.Select(entry => new SoftwareTargetPayloadEntry(
                entry.RelativePath,
                entry.Kind,
                entry.Length,
                entry.Sha256)).ToArray());
        return new SoftwareLaunchCatalogSnapshot(
            AssetId,
            AssetId,
            true,
            7,
            11,
            ImportOperationId,
            PublicationId,
            ImportFingerprint,
            PayloadPath,
            payloadSha,
            3,
            manifest,
            [new(0, "bin/app.exe", arguments ?? [], "bin")]);
    }

    private sealed class FakeCatalog(
        SoftwareLaunchCatalogSnapshot snapshot,
        List<string> events) : ISoftwareLaunchCatalogReader
    {
        public ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
            Guid packageId,
            Guid mediaAssetId,
            CancellationToken cancellationToken)
        {
            events.Add("catalog");
            return ValueTask.FromResult<SoftwareLaunchCatalogSnapshot?>(snapshot);
        }
    }

    private sealed class FakeStartupGate(List<string> events)
        : ISoftwareLaunchStartupAdmissionGate
    {
        public FakeStartupLease Lease { get; private set; } = null!;

        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("admission");
            Lease = new FakeStartupLease(request, cancellationToken);
            return Lease;
        }
    }

    private sealed class FakeStartupLease(
        SoftwareLaunchAdmissionRequest request,
        CancellationToken cancellationToken)
        : ISoftwareLaunchStartupAdmissionLease
    {
        private int disposed;
        public SoftwareLaunchAdmissionRequest Request { get; } = request;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public bool Disposed => Volatile.Read(ref disposed) != 0;
        public void EnsureActive()
        {
            if (Disposed)
                throw new ObjectDisposedException(nameof(FakeStartupLease));
        }
        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref disposed, 1);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeHostFactory(
        FakeHostUse hostUse,
        List<string> events) : ISoftwareLaunchHostUseFactory
    {
        public ValueTask<ISoftwareLaunchHostUse> AcquireAsync(
            IRootClaimLease actualManagedLease,
            ISoftwareLaunchOwnedResources resources,
            CancellationToken cancellationToken)
        {
            events.Add("host");
            AttachedResources = resources;
            hostUse.Reactivate();
            return ValueTask.FromResult<ISoftwareLaunchHostUse>(hostUse);
        }

        public ISoftwareLaunchOwnedResources? AttachedResources
        { get; private set; }
    }

    private sealed class FakeHostUse(List<string> events) : ISoftwareLaunchHostUse
    {
        public bool Active { get; set; }
        public bool Disposed { get; private set; }
        public int DisposeCalls { get; private set; }
        public Exception? DisposeFailure { get; set; }
        public SpaceContext Context => null!;
        public RootIdentitySnapshot SoftwareRoot => null!;
        public void Reactivate()
        {
            Active = true;
            Disposed = false;
        }
        public void EnsureActive(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Active || Disposed)
                throw new InvalidOperationException("host use inactive");
        }
        public ValueTask<SoftwareLaunchHostStartPaths> ResolveStartPathsAsync(
            SoftwareLaunchPlan plan,
            CancellationToken cancellationToken)
        {
            events.Add("resolve");
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new SoftwareLaunchHostStartPaths(
                @"C:\TraceFold\software\app.exe",
                @"C:\TraceFold\software"));
        }
        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            if (DisposeFailure is not null)
            {
                Exception failure = DisposeFailure;
                DisposeFailure = null;
                events.Add("host-dispose-failure");
                throw failure;
            }
            Disposed = true;
            events.Add("host-dispose");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRootLease : IRootClaimLease
    {
        public SpaceContext Context => null!;
        public RootClaimLeaseReference Reference => null!;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeLedger(
        SoftwareLaunchLedgerIntent intent,
        List<string> events) : ISoftwareLaunchLedgerStore
    {
        public SoftwareLaunchLedgerWriteDisposition StartingDisposition
        { get; set; } = SoftwareLaunchLedgerWriteDisposition.Created;
        public Func<SoftwareLaunchLedgerRecord,
            SoftwareLaunchLedgerRecord>? StartingReceiptOverride { get; set; }
        public Dictionary<SoftwareLaunchLedgerState,
            Func<SoftwareLaunchLedgerRecord,
                SoftwareLaunchLedgerRecord>> ReceiptOverrides { get; } = [];
        public Exception? StartingFailureAfterCommitOnce { get; set; }
        public SoftwareLaunchLedgerState? FailureAlwaysState { get; set; }
        public Exception? FailureAlways { get; set; }
        public SoftwareLaunchLedgerState? FailureAfterCommitState { get; set; }
        public Exception? FailureAfterCommitOnce { get; set; }
        public Exception? TransitionFailureOnce { get; set; }
        public Exception? TransitionFailureAlways { get; set; }
        public SoftwareLaunchLedgerRecord? ExitedReceiptOverride { get; set; }
        public SoftwareLaunchLedgerRecord? FindRecordOverride { get; set; }
        public Exception? FindFailureOnce { get; set; }
        public SoftwareLaunchLedgerRecord? Current { get; private set; }
        public List<SoftwareLaunchLedgerTransition> Transitions { get; } = [];
        public int AppendCalls { get; private set; }
        public int FindCalls { get; private set; }

        public void SeedCurrent(SoftwareLaunchLedgerRecord current) =>
            Current = current;

        public Task<SoftwareLaunchLedgerWriteResult> RecordStartingAsync(
            SoftwareLaunchLedgerStart start,
            CancellationToken cancellationToken)
        {
            events.Add("starting");
            cancellationToken.ThrowIfCancellationRequested();
            if (Current is null)
            {
                Current = new(
                    intent,
                    0,
                    SoftwareLaunchLedgerState.Starting,
                    start.RecordedAtUtc);
            }
            else if (Current.Intent != start.Intent)
            {
                throw new SoftwareLaunchLedgerException(
                    SoftwareLaunchLedgerErrorCode.IntentConflict);
            }
            if (StartingFailureAfterCommitOnce is not null)
            {
                Exception failure = StartingFailureAfterCommitOnce;
                StartingFailureAfterCommitOnce = null;
                throw failure;
            }
            SoftwareLaunchLedgerRecord receipt = StartingReceiptOverride
                is null
                ? Current
                : StartingReceiptOverride(Current);
            return Task.FromResult(new SoftwareLaunchLedgerWriteResult(
                receipt,
                StartingDisposition));
        }

        public Task<SoftwareLaunchLedgerWriteResult> AppendTransitionAsync(
            SoftwareLaunchLedgerTransition transition,
            CancellationToken cancellationToken)
        {
            AppendCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            SoftwareLaunchLedgerState targetState =
                SoftwareLaunchLedgerStateMachine.TargetState(transition);
            if (TransitionFailureOnce is not null)
            {
                Exception failure = TransitionFailureOnce;
                TransitionFailureOnce = null;
                events.Add("transition-failure");
                throw failure;
            }
            if (TransitionFailureAlways is not null)
            {
                events.Add("transition-failure");
                throw TransitionFailureAlways;
            }
            if (FailureAlwaysState == targetState
                && FailureAlways is not null)
            {
                events.Add("transition-failure");
                throw FailureAlways;
            }
            SoftwareLaunchLedgerTransition? prior = Transitions.FirstOrDefault(
                item => item.TransitionId == transition.TransitionId);
            if (prior is not null)
            {
                if (prior != transition)
                    throw new SoftwareLaunchLedgerException(
                        SoftwareLaunchLedgerErrorCode.TransitionConflict);
                return Task.FromResult(new SoftwareLaunchLedgerWriteResult(
                    Current!,
                    SoftwareLaunchLedgerWriteDisposition.Idempotent));
            }
            events.Add(transition switch
            {
                SoftwareLaunchCreatedSuspendedTransition => "created",
                SoftwareLaunchRunningTransition => "running",
                SoftwareLaunchUnknownTransition => "unknown",
                SoftwareLaunchNotStartedTransition => "not-started",
                SoftwareLaunchExitedTransition => "exited",
                _ => "transition"
            });
            Transitions.Add(transition);
            Current = SoftwareLaunchLedgerStateMachine.ApplyNew(
                Current!,
                transition);
            if (FailureAfterCommitState == targetState
                && FailureAfterCommitOnce is not null)
            {
                Exception failure = FailureAfterCommitOnce;
                FailureAfterCommitState = null;
                FailureAfterCommitOnce = null;
                throw failure;
            }
            if (transition is SoftwareLaunchExitedTransition
                && ExitedReceiptOverride is not null)
            {
                return Task.FromResult(new SoftwareLaunchLedgerWriteResult(
                    ExitedReceiptOverride,
                    SoftwareLaunchLedgerWriteDisposition.Transitioned));
            }
            if (ReceiptOverrides.TryGetValue(targetState,
                    out Func<SoftwareLaunchLedgerRecord,
                        SoftwareLaunchLedgerRecord>? receiptOverride))
            {
                return Task.FromResult(new SoftwareLaunchLedgerWriteResult(
                    receiptOverride(Current),
                    SoftwareLaunchLedgerWriteDisposition.Transitioned));
            }
            return Task.FromResult(new SoftwareLaunchLedgerWriteResult(
                Current,
                SoftwareLaunchLedgerWriteDisposition.Transitioned));
        }

        public Task<SoftwareLaunchLedgerRecord?> FindAsync(
            Guid launchId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FindCalls++;
            events.Add("find");
            if (FindFailureOnce is not null)
            {
                Exception failure = FindFailureOnce;
                FindFailureOnce = null;
                throw failure;
            }
            return Task.FromResult(FindRecordOverride ?? Current);
        }

        public Task<SoftwareLaunchLedgerActivityObservation> ReadNonterminalAsync(
            SoftwareLaunchLedgerActivityQuery query,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SoftwareLaunchLedgerActivityObservation(
                true,
                Current is not null
                    && SoftwareLaunchLedgerStateMachine.IsNonterminal(Current.State)
                    ? [Current]
                    : []));
    }

    private sealed class FakeNativeFactory(
        List<string> events) : ISoftwareLaunchNativeProcessFactory
    {
        private Task _createGate = Task.CompletedTask;
        public int Creates { get; private set; }
        public List<SoftwareLaunchNativeStartRequest> Requests { get; } = [];
        public SoftwareLaunchNativeCreateResult Result { get; set; } = null!;
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void PauseAfterEntry(Task gate) => _createGate = gate;

        public async ValueTask<SoftwareLaunchNativeCreateResult>
            CreateSuspendedAsync(
                SoftwareLaunchNativeStartRequest request,
                CancellationToken cancellationToken)
        {
            Creates++;
            Requests.Add(request);
            events.Add("native");
            Entered.TrySetResult();
            await _createGate.WaitAsync(cancellationToken);
            return Result;
        }
    }

    private sealed class FakeSuspendedProcess(List<string> events)
        : ISoftwareLaunchSuspendedProcess,
            ISoftwarePublicationCloseAcknowledgement
    {
        private int disposed;
        public SoftwareLaunchProcessMetadata Metadata { get; set; } =
            new(123, 456, "job:fixture");
        public Exception? ResumeFailure { get; set; }
        public SoftwareLaunchTreeExitObservation WaitObservation { get; set; } =
            new(SoftwareLaunchTreeExitKnowledge.Unknown, null,
                "software.launch.tree_exit_unknown");
        public SoftwareLaunchTreeExitObservation TerminateObservation { get; set; } =
            new(SoftwareLaunchTreeExitKnowledge.Unknown, null,
                "software.launch.terminate_unknown");
        public int ResumeCalls { get; private set; }
        public int WaitCalls { get; private set; }
        public int TerminateCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public Exception? DisposeFailure { get; set; }
        public bool DisposeFailureAlways { get; set; }
        public bool SuppressCloseConfirmation { get; set; }
        public bool SoftwarePublicationCloseConfirmed { get; private set; }
        public bool Disposed => Volatile.Read(ref disposed) != 0;

        public SoftwareLaunchResumeResult Resume()
        {
            ResumeCalls++;
            events.Add("resume");
            if (ResumeFailure is not null)
                throw ResumeFailure;
            return new(1);
        }

        public Task<SoftwareLaunchTreeExitObservation> WaitForTreeExitAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WaitCalls++;
            return Task.FromResult(WaitObservation);
        }

        public Task<SoftwareLaunchTreeExitObservation>
            TerminateNeverResumedAndWaitAsync(
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TerminateCalls++;
            WaitCalls++;
            events.Add("terminate-wait");
            if (ResumeCalls != 0)
                throw new InvalidOperationException(
                    "terminate after resume is not allowed");
            return Task.FromResult(TerminateObservation);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            if (DisposeFailure is not null)
            {
                Exception failure = DisposeFailure;
                if (!DisposeFailureAlways)
                    DisposeFailure = null;
                throw failure;
            }
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                events.Add("process-dispose");
                if (!SuppressCloseConfirmation)
                    SoftwarePublicationCloseConfirmed = true;
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAsyncDisposable : IAsyncDisposable
    {
        public bool Disposed { get; private set; }
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAcknowledgedResource(
        List<string> events) :
        IAsyncDisposable,
        ISoftwarePublicationCloseAcknowledgement
    {
        private int disposed;
        public bool AcknowledgeDispose { get; set; }
        public int DisposeCalls { get; private set; }
        public bool Disposed => Volatile.Read(ref disposed) != 0;
        public bool SoftwarePublicationCloseConfirmed { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            events.Add("retained-dispose");
            if (Interlocked.Exchange(ref disposed, 1) == 0
                && AcknowledgeDispose)
                SoftwarePublicationCloseConfirmed = true;
            return ValueTask.CompletedTask;
        }
    }

    private static void AssertExceptionPresent(
        Exception expected,
        Exception? actual)
    {
        var pending = new Stack<Exception>();
        if (actual is not null)
            pending.Push(actual);
        while (pending.Count != 0)
        {
            Exception current = pending.Pop();
            if (ReferenceEquals(current, expected))
                return;
            if (current is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                    pending.Push(inner);
            }
            else if (current.InnerException is not null)
            {
                pending.Push(current.InnerException);
            }
        }
        Assert.Fail("Expected exception was not retained in the primary chain.");
    }

    private static SoftwareLaunchControlledTreeExitEvidence
        ExitEvidenceFor(SoftwareLaunchLedgerRecord record) =>
        new(
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            record.Intent.LaunchId,
            record.Intent.ConfigFingerprint);

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => RecordedAt;
    }
}
