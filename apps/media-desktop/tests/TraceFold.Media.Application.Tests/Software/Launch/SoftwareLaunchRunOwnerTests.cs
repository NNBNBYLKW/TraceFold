using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Launch;

public sealed class SoftwareLaunchRunOwnerTests
{
    private static readonly Guid LaunchId =
        Guid.Parse("10000000-0000-0000-0000-000000000011");
    private static readonly Guid AssetId =
        Guid.Parse("20000000-0000-0000-0000-000000000012");
    private static readonly Guid ImportOperationId =
        Guid.Parse("30000000-0000-0000-0000-000000000013");
    private static readonly Guid PublicationId =
        Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
    private static readonly DateTimeOffset RecordedAt =
        new(2026, 10, 31, 13, 30, 0, TimeSpan.Zero);
    private const string PayloadPath =
        ".tracefold-software-publication-0123456789ABCDEF0123456789ABCDEF/payload";

    [Fact]
    public async Task Terminal_owner_preserves_identity_and_releases_once()
    {
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var run = new FakeRun(terminal);
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var events = new List<string>();
        run.Events = events;
        retained.Events = events;
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, terminal, run, retained);

        Assert.Equal(LaunchId, owner.LaunchId);
        Assert.Same(terminal, owner.Current);
        Assert.False(owner.IsReleased);
        Assert.Empty(events);

        SoftwareLaunchLedgerRecord completed =
            await owner.WaitForExitAsync(
                TestContext.Current.CancellationToken);

        Assert.Same(terminal, completed);
        Assert.True(owner.IsReleased);
        Assert.Equal(["retained-dispose", "run-dispose"], events);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);

        Assert.Same(terminal, await owner.WaitForExitAsync(
            TestContext.Current.CancellationToken));
        await owner.DisposeAsync();
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);
    }

    [Fact]
    public async Task Active_owner_dispose_fails_without_writer_stop_or_cleanup()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var run = new FakeRun(running)
        {
            WaitResult = Record(SoftwareLaunchLedgerState.Exited)
        };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, running, run, retained);

        SoftwareLaunchProducerException error =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());

        Assert.Equal("software.launch.owner_active", error.Code);
        Assert.False(owner.IsReleased);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.False(run.WritersStopped);
        Assert.Equal(0, run.TerminateCalls);

        await owner.WaitForExitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Nonterminal_unknown_with_retainer_only_requires_terminal()
    {
        SoftwareLaunchLedgerRecord unknown = Record(
            SoftwareLaunchLedgerState.Unknown);
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, unknown, run: null, retained);

        SoftwareLaunchProducerException error =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());

        Assert.Equal("software.launch.owner_active", error.Code);
        Assert.False(owner.IsReleased);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Fact]
    public async Task Wait_cancellation_keeps_same_owner_then_terminal_releases()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var run = new FakeRun(running)
        {
            WaitGate = new(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, running, run, retained);
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(20));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => owner.WaitForExitAsync(cancellation.Token));

        Assert.False(owner.IsReleased);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);

        run.WaitGate = null;
        run.WaitResult = terminal;
        SoftwareLaunchLedgerRecord completed =
            await owner.WaitForExitAsync(
                TestContext.Current.CancellationToken);
        Assert.Same(terminal, completed);
        Assert.True(owner.IsReleased);
    }

    [Fact]
    public async Task Child_false_ack_blocks_parent_and_cannot_wash_on_no_op()
    {
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var run = new FakeRun(terminal);
        var retained = new FakeRetainer();
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, terminal, run, retained);

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());
        SoftwareLaunchProducerException second =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());

        Assert.Equal("software.launch.owner_child_cleanup_unknown",
            first.Code);
        Assert.Equal(first.Code, second.Code);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(0, run.DisposeCalls);
        Assert.False(owner.IsReleased);
        Assert.Same(terminal, owner.Current);
    }

    [Fact]
    public async Task Child_without_Ack_contract_fails_before_dispose_or_parent()
    {
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var run = new FakeRun(terminal);
        var retained = new FakeRawRetainer();
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, terminal, run, retained);

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());
        SoftwareLaunchProducerException second =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());

        Assert.Equal("software.launch.owner_child_cleanup_unknown",
            first.Code);
        Assert.Equal(first.Code, second.Code);
        InvalidOperationException inner =
            Assert.IsType<InvalidOperationException>(
                Assert.Single(Assert.IsType<AggregateException>(
                    first.InnerException).InnerExceptions));
        Assert.Equal("software.launch.owner_child_ack_contract_missing",
            inner.Message);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(0, run.DisposeCalls);
        Assert.False(owner.IsReleased);
        Assert.Same(terminal, owner.Current);
    }

    [Fact]
    public async Task Child_throw_then_real_ack_recovers_before_parent()
    {
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var events = new List<string>();
        var run = new FakeRun(terminal) { Events = events };
        var retained = new FakeRetainer
        {
            AcknowledgeDispose = true,
            DisposeFailureOnce =
                new InvalidOperationException("child close failed"),
            Events = events
        };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, terminal, run, retained);

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());
        Assert.Equal("software.launch.owner_child_cleanup_unknown",
            first.Code);
        Assert.Equal(0, run.DisposeCalls);

        await owner.DisposeAsync();

        Assert.True(owner.IsReleased);
        Assert.Equal(2, retained.DisposeCalls);
        Assert.True(retained.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, run.DisposeCalls);
        Assert.Equal(
            ["retained-dispose", "retained-dispose", "run-dispose"],
            events);
    }

    [Fact]
    public async Task Parent_failure_keeps_owner_and_retry_skips_child()
    {
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var events = new List<string>();
        var run = new FakeRun(terminal)
        {
            Events = events,
            DisposeFailureOnce =
                new InvalidOperationException("parent close failed")
        };
        var retained = new FakeRetainer
        {
            AcknowledgeDispose = true,
            Events = events
        };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, terminal, run, retained);

        SoftwareLaunchProducerException first =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());
        Assert.Equal("software.launch.owner_parent_cleanup_unknown",
            first.Code);
        Assert.False(owner.IsReleased);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);

        await owner.DisposeAsync();

        Assert.True(owner.IsReleased);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(2, run.DisposeCalls);
        Assert.Equal(
            ["retained-dispose", "run-dispose", "run-dispose"],
            events);
    }

    [Fact]
    public async Task Unknown_wait_stays_owned_then_same_run_can_exit()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord unknown =
            Record(SoftwareLaunchLedgerState.Unknown) with
            {
                Revision = running.Revision + 1
            };
        SoftwareLaunchLedgerRecord terminal =
            Record(SoftwareLaunchLedgerState.Exited) with
            {
                Revision = unknown.Revision + 1
            };
        var run = new FakeRun(running) { WaitResult = unknown };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, running, run, retained);

        SoftwareLaunchLedgerRecord observed =
            await owner.WaitForExitAsync(
                TestContext.Current.CancellationToken);

        Assert.Same(unknown, observed);
        Assert.Same(unknown, owner.Current);
        Assert.False(owner.IsReleased);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(0, run.TerminateCalls);

        run.WaitResult = terminal;
        Assert.Same(terminal, await owner.WaitForExitAsync(
            TestContext.Current.CancellationToken));
        Assert.True(owner.IsReleased);
        Assert.Equal(1, run.DisposeCalls);
        Assert.Equal(1, retained.DisposeCalls);
    }

    [Fact]
    public async Task Wrong_run_identity_is_rejected_and_same_owner_retries()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord wrong = Record(
            SoftwareLaunchLedgerState.Exited,
            Guid.Parse("90000000-0000-0000-0000-000000000009"));
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var run = new FakeRun(running) { OverrideWaitResult = wrong };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, running, run, retained);

        SoftwareLaunchProducerException error =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.WaitForExitAsync(
                    TestContext.Current.CancellationToken));

        Assert.Equal("software.launch.owner_receipt_binding_unknown",
            error.Code);
        Assert.False(owner.IsReleased);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);

        run.OverrideWaitResult = null;
        run.WaitResult = terminal;
        Assert.Same(terminal, await owner.WaitForExitAsync(
            TestContext.Current.CancellationToken));
        Assert.True(owner.IsReleased);
    }

    [Fact]
    public async Task OwnerGroup_drains_retainer_only_after_typed_cleanup_proof()
    {
        SoftwareLaunchLedgerRecord unknown = Record(
            SoftwareLaunchLedgerState.Unknown);
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, unknown, run: null, retained);
        var group = new SoftwareLaunchOwnerGroup([owner]);

        SoftwareLaunchProducerException direct =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.DisposeAsync().AsTask());
        Assert.Equal("software.launch.owner_active", direct.Code);
        Assert.Equal(0, retained.DisposeCalls);

        SoftwareLaunchServiceCloseObservation observation =
            await group.DrainAsync(TestContext.Current.CancellationToken);

        Assert.True(observation.AllOwnersReleased);
        Assert.Empty(observation.ActiveOwners);
        Assert.Empty(observation.Failures);
        Assert.True(owner.IsReleased);
        Assert.True(group.IsReleased);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.True(retained.SoftwarePublicationCloseConfirmed);
        await group.DisposeAsync();
        Assert.Equal(1, retained.DisposeCalls);
    }

    [Fact]
    public async Task OwnerGroup_does_not_dispose_raw_retainer_without_Ack()
    {
        SoftwareLaunchLedgerRecord unknown = Record(
            SoftwareLaunchLedgerState.Unknown);
        var retained = new FakeRawRetainer();
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, unknown, run: null, retained);
        var group = new SoftwareLaunchOwnerGroup([owner]);

        SoftwareLaunchServiceCloseObservation observation =
            await group.DrainAsync(TestContext.Current.CancellationToken);

        Assert.False(observation.AllOwnersReleased);
        Assert.Same(owner, Assert.Single(observation.ActiveOwners));
        Assert.IsType<SoftwareLaunchProducerException>(
            Assert.Single(observation.Failures));
        Assert.False(owner.IsReleased);
        Assert.False(group.IsReleased);
        Assert.Equal(0, retained.DisposeCalls);
        await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
            () => group.DisposeAsync().AsTask());
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Fact]
    public async Task OwnerGroup_deduplicates_same_owner_reference()
    {
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var run = new FakeRun(terminal);
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, terminal, run, retained);
        var group = new SoftwareLaunchOwnerGroup([owner, owner]);

        Assert.Same(owner, Assert.Single(group.Owners));

        SoftwareLaunchServiceCloseObservation observation =
            await group.DrainAsync(TestContext.Current.CancellationToken);

        Assert.True(observation.AllOwnersReleased);
        Assert.Empty(observation.ActiveOwners);
        Assert.Empty(observation.Failures);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);
    }

    [Fact]
    public async Task Terminal_binding_mismatch_never_releases_owner_resources()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord validTerminal = Record(
            SoftwareLaunchLedgerState.Exited);
        SoftwareLaunchLedgerRecord wrongFullIntent = validTerminal with
        {
            Intent = validTerminal.Intent with
            {
                MetadataVersion = validTerminal.Intent.MetadataVersion + 1
            }
        };
        SoftwareLaunchLedgerIntent wrongConfigIntent =
            validTerminal.Intent with
            {
                ConfigFingerprint = new string('D', 64)
            };
        SoftwareLaunchLedgerRecord wrongConfig = validTerminal with
        {
            Intent = wrongConfigIntent,
            TreeExitEvidence = validTerminal.TreeExitEvidence! with
            {
                ConfigFingerprint = wrongConfigIntent.ConfigFingerprint
            }
        };
        SoftwareLaunchLedgerRecord wrongRevision =
            validTerminal with { Revision = running.Revision };
        SoftwareLaunchLedgerRecord wrongTime = validTerminal with
        {
            UpdatedAtUtc = running.UpdatedAtUtc.AddSeconds(-1)
        };
        SoftwareLaunchLedgerRecord wrongEvidence = validTerminal with
        {
            TreeExitEvidence = validTerminal.TreeExitEvidence! with
            {
                ConfigFingerprint = new string('E', 64)
            }
        };
        var processA = new SoftwareLaunchProcessMetadata(
            123, 456, "job:fixture-a");
        var processB = new SoftwareLaunchProcessMetadata(
            124, 456, "job:fixture-b");
        SoftwareLaunchLedgerRecord runningWithMetadata =
            running with { ProcessMetadata = processA };
        SoftwareLaunchLedgerRecord wrongMetadata = validTerminal with
        {
            ProcessMetadata = processB
        };
        (SoftwareLaunchLedgerRecord Before,
            SoftwareLaunchLedgerRecord Bad,
            bool AdvanceRunCurrent)[] cases =
        [
            (running, wrongFullIntent, true),
            (running, wrongConfig, true),
            (running, wrongRevision, true),
            (running, wrongTime, true),
            (running, wrongEvidence, true),
            (runningWithMetadata, wrongMetadata, true),
            (running, validTerminal, false)
        ];

        foreach ((SoftwareLaunchLedgerRecord before,
            SoftwareLaunchLedgerRecord badTerminal,
            bool advanceRunCurrent) in cases)
        {
            var run = new FakeRun(before)
            {
                WaitResult = badTerminal,
                AdvanceCurrentOnWait = advanceRunCurrent
            };
            var retained = new FakeRetainer { AcknowledgeDispose = true };
            var owner = new SoftwareLaunchRunOwner(
                LaunchId, before, run, retained);

            Exception? failure = await Xunit.Record.ExceptionAsync(
                () => owner.WaitForExitAsync(
                    TestContext.Current.CancellationToken));

            Assert.NotNull(failure);
            Assert.False(owner.IsReleased);
            Assert.Same(before, owner.Current);
            Assert.Equal(0, retained.DisposeCalls);
            Assert.Equal(0, run.DisposeCalls);
        }
    }

    [Fact]
    public async Task Legal_multi_step_run_can_close_on_terminal_record()
    {
        SoftwareLaunchLedgerRecord starting = Record(
            SoftwareLaunchLedgerState.Starting);
        var processA = new SoftwareLaunchProcessMetadata(
            321, 654, "job:fixture-a");
        SoftwareLaunchLedgerRecord createdSuspended = new(
            starting.Intent,
            1,
            SoftwareLaunchLedgerState.CreatedSuspended,
            RecordedAt.AddSeconds(1),
            ProcessMetadata: processA);
        SoftwareLaunchLedgerRecord terminal =
            Record(SoftwareLaunchLedgerState.Exited) with
            {
                Revision = 2,
                UpdatedAtUtc = RecordedAt.AddSeconds(2),
                ProcessMetadata = processA
            };
        var run = new FakeRun(starting)
        {
            ProcessMetadataBinding = processA,
            WaitSequence = [createdSuspended, terminal]
        };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, starting, run, retained);

        SoftwareLaunchLedgerRecord completed =
            await owner.WaitForExitAsync(
                TestContext.Current.CancellationToken);

        Assert.Same(terminal, completed);
        Assert.Equal([createdSuspended, terminal], run.ObservedAdvances);
        Assert.True(owner.IsReleased);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);
    }

    [Fact]
    public async Task Typed_failure_retainers_are_adopted_deduplicated_and_closed()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord terminal = Record(
            SoftwareLaunchLedgerState.Exited);
        var retainedA = new FakeRetainer { AcknowledgeDispose = true };
        var retainedB = new FakeOwnedResourcesRetainer();
        var run = new FakeRun(running);
        var failureA = new SoftwareLaunchProducerException(
            "software.launch.fixture_failure_a",
            SoftwareLaunchProducerStatus.Unknown,
            running,
            retainedResource: retainedA);
        var duplicateFailureA = new SoftwareLaunchProducerException(
            "software.launch.fixture_failure_a_duplicate",
            SoftwareLaunchProducerStatus.Unknown,
            running,
            retainedResource: retainedA);
        var failureB = new SoftwareLaunchProducerException(
            "software.launch.fixture_failure_b",
            SoftwareLaunchProducerStatus.Unknown,
            running,
            retainedResource: retainedB);
        var selfParentFailure = new SoftwareLaunchProducerException(
            "software.launch.fixture_failure_self_parent",
            SoftwareLaunchProducerStatus.Unknown,
            running,
            retainedResource: run);
        run.WaitFailure = new AggregateException(
            failureA, duplicateFailureA, failureB, selfParentFailure);
        var owner = new SoftwareLaunchRunOwner(
            LaunchId, running, run, retainedResource: null);

        await Assert.ThrowsAsync<AggregateException>(
            () => owner.WaitForExitAsync(
                TestContext.Current.CancellationToken));

        Assert.False(owner.IsReleased);
        Assert.Same(running, owner.Current);
        Assert.Equal(0, retainedA.DisposeCalls);
        Assert.Equal(0, retainedB.DisposeCalls);
        Assert.Equal(0, run.DisposeCalls);

        run.WaitFailure = null;
        run.WaitResult = terminal;
        await owner.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.True(owner.IsReleased);
        Assert.Equal(1, retainedA.DisposeCalls);
        Assert.Equal(1, retainedB.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);
    }

    private static SoftwareLaunchLedgerIntent Intent(Guid launchId) => new(
        launchId,
        AssetId,
        AssetId,
        ImportOperationId,
        PublicationId,
        0,
        7,
        11,
        new string('C', 64),
        new string('A', 64),
        PayloadPath,
        new string('B', 64),
        3,
        PayloadPath + "/bin/app.exe",
        1,
        new string('F', 64));

    private static SoftwareLaunchLedgerRecord Record(
        SoftwareLaunchLedgerState state,
        Guid? launchId = null)
    {
        Guid actualLaunchId = launchId ?? LaunchId;
        SoftwareLaunchLedgerIntent intent = Intent(actualLaunchId);
        return state switch
        {
            SoftwareLaunchLedgerState.Starting =>
                new(intent, 0, state, RecordedAt),
            SoftwareLaunchLedgerState.Unknown =>
                new(intent, 1, state, RecordedAt.AddSeconds(1),
                    "software.launch.fixture_unknown"),
            SoftwareLaunchLedgerState.Exited =>
                new(intent, 2, state, RecordedAt.AddSeconds(2),
                    TreeExitEvidence: new(
                        Guid.Parse("40000000-0000-0000-0000-000000000014"),
                        actualLaunchId,
                        intent.ConfigFingerprint)),
            _ => new(intent, 1, state, RecordedAt.AddSeconds(1))
        };
    }

    private sealed class FakeRun(SoftwareLaunchLedgerRecord current)
        : ISoftwareLaunchRun
    {
        public Guid LaunchId { get; set; } = current.Intent.LaunchId;
        public SoftwareLaunchLedgerRecord Current { get; set; } = current;
        public SoftwareLaunchProcessMetadata? ProcessMetadataBinding
        {
            get;
            set;
        } = current.ProcessMetadata;
        public SoftwareLaunchLedgerRecord WaitResult { get; set; } = current;
        public SoftwareLaunchLedgerRecord? OverrideWaitResult { get; set; }
        public TaskCompletionSource<SoftwareLaunchLedgerRecord>? WaitGate
        {
            get;
            set;
        }
        public Exception? WaitFailure { get; set; }
        public Exception? DisposeFailureOnce { get; set; }
        public List<string> Events { get; set; } = [];
        public bool AdvanceCurrentOnWait { get; set; } = true;
        public IReadOnlyList<SoftwareLaunchLedgerRecord>? WaitSequence
        {
            get;
            set;
        }
        public List<SoftwareLaunchLedgerRecord> ObservedAdvances { get; } = [];
        public int WaitCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public int TerminateCalls { get; private set; }
        public bool WritersStopped { get; set; }

        public async Task<SoftwareLaunchLedgerRecord> WaitForExitAsync(
            CancellationToken cancellationToken)
        {
            WaitCalls++;
            if (WaitFailure is not null)
                throw WaitFailure;
            if (WaitSequence is not null)
            {
                ObservedAdvances.Clear();
                foreach (SoftwareLaunchLedgerRecord next in WaitSequence)
                {
                    Current = next;
                    ObservedAdvances.Add(next);
                }
                return Current;
            }
            if (WaitGate is not null)
            {
                SoftwareLaunchLedgerRecord result =
                    await WaitGate.Task.WaitAsync(cancellationToken);
                if (AdvanceCurrentOnWait)
                    Current = result;
                return result;
            }
            SoftwareLaunchLedgerRecord completed =
                OverrideWaitResult ?? WaitResult;
            if (AdvanceCurrentOnWait)
                Current = completed;
            return completed;
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            Events.Add("run-dispose");
            if (DisposeFailureOnce is not null)
            {
                Exception failure = DisposeFailureOnce;
                DisposeFailureOnce = null;
                throw failure;
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRetainer :
        IAsyncDisposable,
        ISoftwarePublicationCloseAcknowledgement
    {
        public bool AcknowledgeDispose { get; set; }
        public Exception? DisposeFailureOnce { get; set; }
        public List<string> Events { get; set; } = [];
        public int DisposeCalls { get; private set; }
        public bool SoftwarePublicationCloseConfirmed { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            Events.Add("retained-dispose");
            if (DisposeFailureOnce is not null)
            {
                Exception failure = DisposeFailureOnce;
                DisposeFailureOnce = null;
                throw failure;
            }
            if (AcknowledgeDispose)
                SoftwarePublicationCloseConfirmed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRawRetainer : IAsyncDisposable
    {
        public int DisposeCalls { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeOwnedResourcesRetainer :
        IAsyncDisposable,
        ISoftwareLaunchOwnedResources,
        ISoftwarePublicationCloseAcknowledgement
    {
        public int DisposeCalls { get; private set; }
        public bool SoftwareLaunchLifetimeResolved => true;
        public bool SoftwareLaunchResourcesClosed { get; private set; }
        public bool SoftwarePublicationCloseConfirmed =>
            SoftwareLaunchResourcesClosed;

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            SoftwareLaunchResourcesClosed = true;
            return ValueTask.CompletedTask;
        }
    }
}
