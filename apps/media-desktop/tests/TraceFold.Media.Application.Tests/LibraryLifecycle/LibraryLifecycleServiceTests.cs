using System.Text.Json;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using Xunit;

namespace TraceFold.Media.Application.Tests.LibraryLifecycle;

/// <summary>CLR substitutes only. No production admission, DB, filesystem, Host or OS proof.</summary>
public sealed class LibraryLifecycleServiceTests
{
    [Fact]
    public void Construction_does_not_read_scope_assets_or_operations()
    {
        var store = new MemoryStore();
        _ = new LibraryLifecycleService(store);
        Assert.Equal(0, store.Reads);
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData(LibraryLifecycleState.Active, LibraryLifecycleAction.Archive, LibraryLifecycleState.Archived)]
    [InlineData(LibraryLifecycleState.Active, LibraryLifecycleAction.Remove, LibraryLifecycleState.Removed)]
    [InlineData(LibraryLifecycleState.Archived, LibraryLifecycleAction.Remove, LibraryLifecycleState.Removed)]
    [InlineData(LibraryLifecycleState.Archived, LibraryLifecycleAction.Restore, LibraryLifecycleState.Active)]
    [InlineData(LibraryLifecycleState.Removed, LibraryLifecycleAction.Restore, LibraryLifecycleState.Active)]
    public async Task Transitions_keep_the_same_asset_and_complete_metadata_reference_graph(
        LibraryLifecycleState before, LibraryLifecycleAction action, LibraryLifecycleState after)
    {
        var store = new MemoryStore(before);
        MemoryGraph graph = store.Graph;
        string original = JsonSerializer.Serialize(graph);
        LibraryLifecycleBinding binding = store.Item!.Binding;
        LibraryLifecyclePreview preview = await Ready(store, action, TestContext.Current.CancellationToken);
        Assert.Equal(before, store.Item!.State);
        Assert.Equal(0, store.Applied);
        LibraryLifecycleResult result = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, result.Status);
        Assert.Equal(after, store.Item!.State);
        Assert.Equal(binding with { LifecycleVersion = binding.LifecycleVersion + 1 }, store.Item!.Binding);
        Assert.Same(graph, store.Graph);
        Assert.Equal(original, JsonSerializer.Serialize(store.Graph));
        Assert.Equal(graph.Id, store.Item!.Binding.AssetId);
        Assert.Equal(graph.Id, store.PathOwners[binding.NormalizedRelativePath]);
    }

    [Fact]
    public async Task Archive_remove_restore_is_a_state_roundtrip_without_a_new_id_or_graph_reconstruction()
    {
        var store = new MemoryStore();
        string original = JsonSerializer.Serialize(store.Graph);
        var operations = new List<Guid>();
        foreach (LibraryLifecycleAction action in new[] { LibraryLifecycleAction.Archive, LibraryLifecycleAction.Remove, LibraryLifecycleAction.Restore })
        {
            LibraryLifecyclePreview preview = await Ready(store, action, TestContext.Current.CancellationToken);
            operations.Add(preview.Request.OperationId);
            Assert.Equal(LibraryLifecycleStatus.Committed,
                (await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken)).Status);
        }
        Assert.Equal(LibraryLifecycleState.Active, store.Item!.State);
        Assert.Equal(4, store.Item!.Binding.LifecycleVersion);
        Assert.Equal(original, JsonSerializer.Serialize(store.Graph));
        Assert.Equal(operations.Order(), store.Operations.Keys.Order());
    }

    [Fact]
    public async Task Logical_archive_does_not_repair_or_rewrite_missing_availability()
    {
        var store = new MemoryStore { ExternalAvailability = "Missing" };
        store.Item = store.Item! with { ContentState = LibraryLifecycleContentState.Missing };
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        Assert.Equal("Missing", store.ExternalAvailability);
        Assert.Equal(LibraryLifecycleContentState.Missing, store.Item!.ContentState);
    }

    [Fact]
    public async Task A_scope_clone_with_identical_values_is_not_the_current_store_binding()
    {
        var store = new MemoryStore();
        var clone = new LibraryLifecycleHostScope(store.Scope.IdentityState, store.Scope.SpaceId, store.Scope.SessionEpoch);
        LibraryLifecycleResult result = await store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Archive) with
            { ExpectedScope = clone }, TestContext.Current.CancellationToken);
        AssertIssue(result, LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.WrongScope);
        Assert.Equal(0, store.AssetReads);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task A_preview_from_another_host_cannot_change_a_colliding_asset_id()
    {
        var first = new MemoryStore();
        var second = new MemoryStore(assetId: first.Graph.Id);
        LibraryLifecyclePreview preview = await Ready(first, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        AssertIssue(await second.Service.CommitAsync(preview, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.WrongScope);
        Assert.Equal(LibraryLifecycleState.Active, second.Item!.State);
        Assert.Equal(0, second.Commits);
    }

    [Fact]
    public async Task Legacy_scope_keeps_its_unassigned_identity()
    {
        var store = new MemoryStore(legacy: true);
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        LibraryLifecycleResult result = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, result.Status);
        Assert.Equal(SpaceIdentityState.LegacyUnassigned, result.Operation!.ResultBinding.Scope.IdentityState);
        Assert.False(result.Operation.ResultBinding.Scope.SpaceId.IsAssigned);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stale_metadata_or_lifecycle_version_is_rejected(bool metadata)
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        if (metadata) store.Graph.Metadata["title"] = "concurrent title";
        store.Item = store.Item! with { Binding = metadata
            ? store.Item!.Binding with { MetadataVersion = 8 }
            : store.Item!.Binding with { LifecycleVersion = 2 } };
        AssertIssue(await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.VersionConflict, LibraryLifecycleCode.StaleVersion);
        Assert.Equal(0, store.Commits);
        if (metadata) Assert.Equal("concurrent title", store.Graph.Metadata["title"]);
    }

    [Theory]
    [InlineData(LibraryLifecycleState.Active)]
    [InlineData(LibraryLifecycleState.Archived)]
    [InlineData(LibraryLifecycleState.Removed)]
    public async Task Any_other_asset_state_still_occupies_the_reserved_path(LibraryLifecycleState otherState)
    {
        var store = new MemoryStore(LibraryLifecycleState.Removed);
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Restore, TestContext.Current.CancellationToken);
        Guid other = Guid.NewGuid();
        store.OtherAssetStates[other] = otherState;
        store.PathOwners[store.Item!.Binding.NormalizedRelativePath] = other;
        AssertIssue(await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.PathOccupied);
        Assert.Equal(LibraryLifecycleState.Removed, store.Item!.State);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task Content_identity_change_without_metadata_change_does_not_silently_restore_a_replacement()
    {
        var store = new MemoryStore(LibraryLifecycleState.Removed);
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Restore, TestContext.Current.CancellationToken);
        store.Item = store.Item! with { Binding = store.Item!.Binding with
            { Content = store.Item!.Binding.Content! with { Sha256 = new string('B', 64) } } };
        AssertIssue(await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ContentChanged);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task Commit_keeps_the_current_reference_graph_instead_of_writing_back_the_preview_graph()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        store.Graph.References["reading-progress"] = "new-current-page/0.75";
        store.Graph.References["audio-queue-reference"] = Guid.NewGuid().ToString("D");
        string current = JsonSerializer.Serialize(store.Graph);
        Assert.Equal(LibraryLifecycleStatus.Committed,
            (await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(current, JsonSerializer.Serialize(store.Graph));
        Assert.Equal(7, store.Item!.Binding.MetadataVersion);
    }

    [Fact]
    public async Task Active_archived_active_aba_does_not_revalidate_an_old_confirmation()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview old = await Ready(store, LibraryLifecycleAction.Remove, TestContext.Current.CancellationToken);
        string path = old.Binding.NormalizedRelativePath;
        foreach (LibraryLifecycleAction action in new[] { LibraryLifecycleAction.Archive, LibraryLifecycleAction.Restore })
        {
            LibraryLifecyclePreview current = await Ready(store, action, TestContext.Current.CancellationToken);
            Assert.Equal(LibraryLifecycleStatus.Committed,
                (await store.Service.CommitAsync(current, TestContext.Current.CancellationToken)).Status);
        }
        Assert.Equal(LibraryLifecycleState.Active, store.Item!.State);
        Assert.Equal(old.Binding.MetadataVersion, store.Item!.Binding.MetadataVersion);
        Assert.Equal(path, store.Item!.Binding.NormalizedRelativePath);
        Assert.Equal(3, store.Item!.Binding.LifecycleVersion);
        int applied = store.Applied;
        AssertIssue(await store.Service.CommitAsync(old, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.VersionConflict, LibraryLifecycleCode.StaleVersion);
        Assert.Equal(applied, store.Applied);
        Assert.False(store.Operations.ContainsKey(old.Request.OperationId));
        LibraryLifecyclePreview fresh = await Ready(store, LibraryLifecycleAction.Remove, TestContext.Current.CancellationToken);
        Assert.Equal(3, fresh.Request.ExpectedLifecycleVersion);
        Assert.Equal(LibraryLifecycleStatus.Committed,
            (await store.Service.CommitAsync(fresh, TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Unrelated_asset_playback_and_bookmark_changes_do_not_invalidate_this_preview()
    {
        var store = new MemoryStore();
        var unrelated = new MemoryGraph(Guid.NewGuid());
        store.Item = store.Item! with { Blockers = [new(LibraryLifecycleBlockerKind.PlayerUse, Guid.NewGuid(),
            unrelated.Id, "OTHER/AUDIO.M4A")] };
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        unrelated.References["reading-progress"] = "unrelated-new-page/0.8";
        LibraryLifecycleResult result = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, result.Status);
        Assert.Equal("unrelated-new-page/0.8", unrelated.References["reading-progress"]);
        Assert.Equal(preview.Binding.MetadataVersion, store.Item!.Binding.MetadataVersion);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_same_asset_or_same_path_use_is_a_relevant_blocker(bool sameAsset)
    {
        var store = new MemoryStore();
        var use = new LibraryLifecycleBlocker(LibraryLifecycleBlockerKind.ReaderUse, Guid.NewGuid(),
            sameAsset ? store.Graph.Id : Guid.NewGuid(), sameAsset ? "OLD/OTHER.CBZ" : store.Item!.Binding.NormalizedRelativePath);
        store.Item = store.Item! with { Blockers = [use] };
        LibraryLifecycleResult result = await store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Remove), TestContext.Current.CancellationToken);
        AssertIssue(result, LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ActiveWork);
        Assert.Equal(use, Assert.Single(result.Issues).Blocker);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Real_source_row_or_carrier_type_change_is_not_hidden_by_equal_hash_and_length(bool sourceRow)
    {
        var store = new MemoryStore(LibraryLifecycleState.Removed);
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Restore, TestContext.Current.CancellationToken);
        LibraryLifecycleContentIdentity content = store.Item!.Binding.Content!;
        store.Item = store.Item! with { Binding = store.Item!.Binding with { Content = sourceRow
            ? content with { SourceVersionId = Guid.NewGuid() }
            : content with { EntryKind = LibraryAssetEntryKind.ImageDirectory } } };
        AssertIssue(await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ContentChanged);
        Assert.Equal(0, store.Applied);
    }

    [Fact]
    public async Task Missing_real_content_identity_stays_pending_without_fabricated_versions()
    {
        var store = new MemoryStore(LibraryLifecycleState.Removed);
        store.Item = store.Item! with { Binding = store.Item!.Binding with { Content = null },
            ContentState = LibraryLifecycleContentState.Unknown };
        AssertIssue(await store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Restore), TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Pending, LibraryLifecycleCode.ContentUnknown);
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData(LibraryLifecycleContentState.Unknown, LibraryLifecycleCode.ContentUnknown)]
    [InlineData(LibraryLifecycleContentState.Missing, LibraryLifecycleCode.ContentMissing)]
    public async Task Restore_requires_known_matching_content(LibraryLifecycleContentState state, string code)
    {
        var store = new MemoryStore(LibraryLifecycleState.Removed);
        store.Item = store.Item! with { ContentState = state };
        AssertIssue(await store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Restore), TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Pending, code);
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData("access", LibraryLifecycleCode.AccessUnknown)]
    [InlineData("path", LibraryLifecycleCode.PathUnknown)]
    [InlineData("blockers", LibraryLifecycleCode.BlockersUnknown)]
    public async Task Unknown_admission_or_reservations_or_work_facts_are_pending(string fact, string code)
    {
        var store = new MemoryStore();
        if (fact == "access") store.Item = store.Item! with { Access = LibraryLifecycleAccess.Unknown };
        if (fact == "path") store.PathUnknown = true;
        if (fact == "blockers") store.Item = store.Item! with { BlockersKnown = false };
        AssertIssue(await store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Remove), TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Pending, code);
    }

    [Theory]
    [InlineData(LibraryLifecycleBlockerKind.Conflict)]
    [InlineData(LibraryLifecycleBlockerKind.Ingest)]
    [InlineData(LibraryLifecycleBlockerKind.Cleanup)]
    [InlineData(LibraryLifecycleBlockerKind.ReaderUse)]
    [InlineData(LibraryLifecycleBlockerKind.PlayerUse)]
    public async Task Blocking_reports_the_concrete_active_fact_not_the_retained_reference_count(LibraryLifecycleBlockerKind kind)
    {
        var store = new MemoryStore();
        var blocker = new LibraryLifecycleBlocker(kind, Guid.NewGuid(), store.Graph.Id, store.Item!.Binding.NormalizedRelativePath);
        store.Item = store.Item! with { Blockers = [blocker] };
        LibraryLifecycleResult result = await store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Archive), TestContext.Current.CancellationToken);
        AssertIssue(result, LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ActiveWork);
        Assert.Equal(blocker, Assert.Single(result.Issues).Blocker);
    }

    [Fact]
    public async Task Store_rechecks_reader_admission_at_the_atomic_commit_boundary()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Remove, TestContext.Current.CancellationToken);
        var blocker = new LibraryLifecycleBlocker(LibraryLifecycleBlockerKind.ReaderUse, Guid.NewGuid(),
            store.Graph.Id, store.Item!.Binding.NormalizedRelativePath);
        store.BeforeAtomic = () => store.Item = store.Item! with { Blockers = [blocker] };
        LibraryLifecycleResult result = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        AssertIssue(result, LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ActiveWork);
        Assert.Equal(1, store.Commits);
        Assert.Equal(0, store.Applied);
        Assert.Equal(LibraryLifecycleState.Active, store.Item!.State);
    }

    [Fact]
    public async Task Atomic_cas_failure_is_not_reported_as_committed()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        store.BeforeAtomic = () => store.Item = store.Item! with { Binding = store.Item!.Binding with { LifecycleVersion = 2 } };
        AssertIssue(await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.VersionConflict, LibraryLifecycleCode.StaleVersion);
        Assert.Empty(store.Operations);
    }

    [Fact]
    public async Task Duplicate_operation_replays_the_same_receipt_without_a_second_change()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        LibraryLifecycleResult first = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        LibraryLifecycleResult second = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, second.Status);
        Assert.Same(first.Operation, second.Operation);
        Assert.Equal(1, store.Commits);
        Assert.Equal(1, store.Applied);
    }

    [Fact]
    public async Task Decoded_same_epoch_receipt_replays_without_replacing_its_historical_scope_with_the_live_object()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        store.DecodeForRead = HistoricalCopy;
        LibraryLifecycleResult result = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, result.Status);
        LibraryLifecycleRecordedOperation operation = Assert.IsType<LibraryLifecycleRecordedOperation>(result.Operation);
        LibraryLifecycleHostScope historical = operation.Intent.Request.ExpectedScope;
        Assert.NotSame(store.Scope, historical);
        Assert.Equal(store.Scope.SessionEpoch, historical.SessionEpoch);
        Assert.Same(historical, operation.Intent.Binding.Scope);
        Assert.Same(historical, operation.ResultBinding.Scope);
        Assert.Equal(1, store.Commits);
        Assert.Equal(1, store.Applied);
    }

    [Fact]
    public async Task Reusing_an_operation_id_with_a_different_payload_is_rejected()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        LibraryLifecyclePreview changed = preview with { Request = preview.Request with { Action = LibraryLifecycleAction.Remove },
            TargetState = LibraryLifecycleState.Removed };
        AssertIssue(await store.Service.CommitAsync(changed, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.OperationConflict, LibraryLifecycleCode.OperationConflict);
        Assert.Equal(1, store.Applied);
    }

    [Fact]
    public async Task Same_operation_committed_after_the_preflight_read_is_replayed_inside_the_atomic_store_call()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        store.BeforeAtomic = () =>
        {
            LibraryLifecycleBinding after = preview.Binding with { LifecycleVersion = preview.Binding.LifecycleVersion + 1 };
            store.Item = store.Item! with { State = preview.TargetState, Binding = after };
            store.Operations.Add(preview.Request.OperationId, new(preview, after));
            store.Applied++;
        };
        LibraryLifecycleResult result = await store.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, result.Status);
        Assert.Same(store.Operations[preview.Request.OperationId], result.Operation);
        Assert.Equal(1, store.Applied);
        Assert.Equal(2, store.Item!.Binding.LifecycleVersion);
    }

    [Fact]
    public async Task Acknowledged_commit_remains_committed_when_cancellation_arrives_afterward()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Remove, cancel.Token);
        store.AfterCommit = _ => cancel.Cancel();
        LibraryLifecycleResult result = await store.Service.CommitAsync(preview, cancel.Token);
        Assert.True(cancel.IsCancellationRequested);
        Assert.Equal(LibraryLifecycleStatus.Committed, result.Status);
        Assert.Equal(LibraryLifecycleState.Removed, store.Item!.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lost_commit_acknowledgement_is_unknown_and_can_be_queried_without_reapplying(bool cancelled)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, cancel.Token);
        Exception primary = cancelled ? new OperationCanceledException("supplied acknowledgement cancellation")
            : new IOException("supplied acknowledgement loss");
        store.AfterCommit = _ => { if (cancelled) cancel.Cancel(); throw primary; };
        LibraryLifecycleServiceException failure = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() =>
            store.Service.CommitAsync(preview, cancel.Token));
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(LibraryLifecycleCommitKnowledge.Unknown, failure.CommitKnowledge);
        Assert.Equal(preview.Request.OperationId, failure.OperationId);
        Assert.Equal(LibraryLifecycleStatus.Committed,
            (await store.Service.GetOperationAsync(store.Scope, failure.OperationId, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(1, store.Applied);
    }

    [Fact]
    public async Task Known_denied_access_is_blocked_without_dispatching_a_write()
    {
        var store = new MemoryStore();
        store.Item = store.Item! with { Access = LibraryLifecycleAccess.Denied };
        AssertIssue(await store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Remove), TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.AccessDenied);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task A_receipt_that_changes_metadata_cannot_be_reported_as_a_valid_lifecycle_commit()
    {
        var store = new MemoryStore { BadAcknowledgement = true };
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        LibraryLifecycleServiceException failure = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() =>
            store.Service.CommitAsync(preview, TestContext.Current.CancellationToken));
        Assert.Equal(LibraryLifecycleCode.StoreContract, failure.Code);
        Assert.Equal(LibraryLifecycleCommitKnowledge.Unknown, failure.CommitKnowledge);
        Assert.NotNull(failure.Operation);
        Assert.Equal(1, store.Applied);
        Assert.Equal(preview.Binding.MetadataVersion, store.Item!.Binding.MetadataVersion);
    }

    [Fact]
    public async Task Typed_committed_cleanup_failure_preserves_commit_receipt_primary_and_cleanup()
    {
        var store = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(store, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        var primary = new IOException("supplied close failure after commit");
        var cleanup = new OperationCanceledException("supplied cleanup");
        LibraryLifecycleServiceException? supplied = null;
        store.AfterCommit = operation =>
        {
            supplied = new LibraryLifecycleServiceException(LibraryLifecycleCode.StoreFailed,
                LibraryLifecyclePhase.Commit, preview.Request.OperationId, LibraryLifecycleCommitKnowledge.Committed, primary, operation, [cleanup]);
            throw supplied;
        };
        LibraryLifecycleServiceException failure = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() =>
            store.Service.CommitAsync(preview, TestContext.Current.CancellationToken));
        Assert.Same(supplied, failure);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Same(cleanup, Assert.Single(failure.CleanupFailures));
        Assert.Equal(LibraryLifecycleCommitKnowledge.Committed, failure.CommitKnowledge);
        Assert.NotNull(failure.Operation);
        Assert.Equal(1, store.Applied);
    }

    [Fact]
    public async Task Read_failure_is_not_an_empty_asset_and_does_not_dispatch_a_commit()
    {
        var primary = new IOException("supplied read failure");
        var store = new MemoryStore { ReadFailure = primary };
        LibraryLifecycleServiceException failure = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() =>
            store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Remove), TestContext.Current.CancellationToken));
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(LibraryLifecycleCommitKnowledge.NotAttempted, failure.CommitKnowledge);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task Historical_acknowledgement_does_not_reactivate_an_old_host_scope()
    {
        var first = new MemoryStore();
        LibraryLifecyclePreview preview = await Ready(first, LibraryLifecycleAction.Archive, TestContext.Current.CancellationToken);
        LibraryLifecycleResult old = await first.Service.CommitAsync(preview, TestContext.Current.CancellationToken);
        var currentScope = new LibraryLifecycleHostScope(first.Scope.IdentityState, first.Scope.SpaceId, Guid.NewGuid());
        var reopened = new MemoryStore(assetId: first.Graph.Id, scope: currentScope) { DecodeForRead = HistoricalCopy };
        reopened.Operations.Add(preview.Request.OperationId, old.Operation!);
        LibraryLifecycleResult queried = await reopened.Service.GetOperationAsync(reopened.Scope, preview.Request.OperationId,
            TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, queried.Status);
        LibraryLifecycleRecordedOperation historical = Assert.IsType<LibraryLifecycleRecordedOperation>(queried.Operation);
        Assert.Equal(first.Scope.SessionEpoch, historical.Intent.Request.ExpectedScope.SessionEpoch);
        Assert.NotEqual(currentScope.SessionEpoch, historical.Intent.Request.ExpectedScope.SessionEpoch);
        Assert.Same(historical.Intent.Request.ExpectedScope, historical.Intent.Binding.Scope);
        Assert.Same(historical.Intent.Request.ExpectedScope, historical.ResultBinding.Scope);
        AssertIssue(await reopened.Service.CommitAsync(preview, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.WrongScope);
        LibraryLifecyclePreview rescopeAttempt = preview with { Request = preview.Request with { ExpectedScope = currentScope },
            Binding = preview.Binding with { Scope = currentScope } };
        AssertIssue(await reopened.Service.CommitAsync(rescopeAttempt, TestContext.Current.CancellationToken),
            LibraryLifecycleStatus.OperationConflict, LibraryLifecycleCode.OperationConflict);
        Assert.Equal(0, reopened.Commits);
        Assert.Equal(0, reopened.Applied);
    }

    [Fact]
    public async Task Precancelled_request_does_not_read_or_mutate_the_store()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        var store = new MemoryStore();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.Service.PreviewAsync(store.Request(LibraryLifecycleAction.Archive), cancel.Token));
        Assert.Equal(0, store.Reads);
        Assert.Equal(0, store.Applied);
    }

    private static void AssertIssue(LibraryLifecycleResult result, LibraryLifecycleStatus status, string code)
    { Assert.Equal(status, result.Status); Assert.Equal(code, Assert.Single(result.Issues).Code); Assert.Null(result.Preview); }
    private static async Task<LibraryLifecyclePreview> Ready(MemoryStore store, LibraryLifecycleAction action, CancellationToken token)
    {
        LibraryLifecycleResult result = await store.Service.PreviewAsync(store.Request(action), token);
        Assert.Equal(LibraryLifecycleStatus.Ready, result.Status);
        return Assert.IsType<LibraryLifecyclePreview>(result.Preview);
    }
    private static LibraryLifecycleRecordedOperation HistoricalCopy(LibraryLifecycleRecordedOperation operation)
    {
        LibraryLifecycleHostScope source = operation.Intent.Request.ExpectedScope;
        var historical = new LibraryLifecycleHostScope(source.IdentityState, source.SpaceId, source.SessionEpoch);
        LibraryLifecyclePreview intent = operation.Intent with { Request = operation.Intent.Request with { ExpectedScope = historical },
            Binding = operation.Intent.Binding with { Scope = historical } };
        return new(intent, operation.ResultBinding with { Scope = historical });
    }

    private sealed class MemoryGraph(Guid id)
    {
        public Guid Id { get; } = id;
        public Dictionary<string, string> Metadata { get; } = new() { ["title"] = "原书", ["notes"] = "keep complete metadata" };
        public Guid[] Authors { get; } = [Guid.NewGuid(), Guid.NewGuid()];
        public Guid SeriesId { get; } = Guid.NewGuid();
        public Guid[] Tags { get; } = [Guid.NewGuid()];
        public Dictionary<string, string> References { get; } = new()
        {
            ["comic-source-version"] = Guid.NewGuid().ToString("D"), ["bookmark-page"] = Guid.NewGuid().ToString("D"),
            ["reading-progress"] = "page-id/0.42/version-9", ["audio-queue-reference"] = Guid.NewGuid().ToString("D"),
            ["original-path"] = "BOOKS/VOLUME.CBZ"
        };
    }

    private sealed class MemoryStore : ILibraryLifecycleStore
    {
        public readonly LibraryLifecycleHostScope Scope;
        public readonly LibraryLifecycleService Service;
        public readonly MemoryGraph Graph;
        public LibraryLifecycleSnapshot? Item;
        public readonly Dictionary<Guid, LibraryLifecycleRecordedOperation> Operations = [];
        public readonly Dictionary<string, Guid> PathOwners = new(StringComparer.Ordinal);
        public readonly Dictionary<Guid, LibraryLifecycleState> OtherAssetStates = [];
        public int Reads, AssetReads, Commits, Applied;
        public bool PathUnknown, BadAcknowledgement;
        public string ExternalAvailability = "Available";
        public Exception? ReadFailure;
        public Action? BeforeAtomic;
        public Action<LibraryLifecycleRecordedOperation>? AfterCommit;
        public Func<LibraryLifecycleRecordedOperation, LibraryLifecycleRecordedOperation>? DecodeForRead;

        public MemoryStore(LibraryLifecycleState state = LibraryLifecycleState.Active, Guid? assetId = null, bool legacy = false,
            LibraryLifecycleHostScope? scope = null)
        {
            // These identities are fixture metadata, not OS exclusion or DB authorization.
            Scope = scope ?? new(legacy ? SpaceIdentityState.LegacyUnassigned : SpaceIdentityState.Assigned,
                legacy ? default : new SpaceId(Guid.NewGuid()), Guid.NewGuid());
            Graph = new(assetId ?? Guid.NewGuid());
            var content = new LibraryLifecycleContentIdentity(MediaKind.Comic, LibraryAssetEntryKind.File,
                new string('A', 64), 1024, Guid.Parse(Graph.References["comic-source-version"]));
            var binding = new LibraryLifecycleBinding(Scope, Graph.Id, 7, 1, content, "BOOKS/VOLUME.CBZ");
            Item = new(binding, state, LibraryLifecycleAccess.Permitted, LibraryLifecycleContentState.Matches,
                LibraryLifecyclePathState.ReservedForAsset, Graph.Id, true, []);
            PathOwners.Add(binding.NormalizedRelativePath, Graph.Id);
            Service = new(this);
        }
        public LibraryLifecycleRequest Request(LibraryLifecycleAction action) =>
            new(Scope, Guid.NewGuid(), Graph.Id, action, Item!.Binding.MetadataVersion, Item!.Binding.LifecycleVersion);
        public Task<LibraryLifecycleHostScope> GetScopeAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); Reads++; return Task.FromResult(Scope); }
        public Task<LibraryLifecycleSnapshot?> InspectAsync(Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Reads++; AssetReads++;
            if (ReadFailure is not null) throw ReadFailure;
            return Task.FromResult(id == Graph.Id ? Project() : null);
        }
        public Task<LibraryLifecycleRecordedOperation?> FindOperationAsync(Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Reads++;
            LibraryLifecycleRecordedOperation? operation = Operations.GetValueOrDefault(id);
            return Task.FromResult(operation is null ? null : DecodeForRead?.Invoke(operation) ?? operation);
        }
        private LibraryLifecycleSnapshot? Project()
        {
            if (Item is null) return null;
            bool found = PathOwners.TryGetValue(Item.Binding.NormalizedRelativePath, out Guid owner);
            return Item with { PathOwnerAssetId = found ? owner : null, PathState = PathUnknown ? LibraryLifecyclePathState.Unknown
                : !found ? LibraryLifecyclePathState.MissingReservation
                : owner == Graph.Id ? LibraryLifecyclePathState.ReservedForAsset : LibraryLifecyclePathState.OccupiedByAnother };
        }
        public Task<LibraryLifecycleStoreResult> TryCommitAsync(LibraryLifecyclePreview expected, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Commits++; BeforeAtomic?.Invoke();
            if (Operations.TryGetValue(expected.Request.OperationId, out LibraryLifecycleRecordedOperation? recorded))
                return recorded.Intent == expected
                    ? Task.FromResult(new LibraryLifecycleStoreResult(LibraryLifecycleStatus.Committed, recorded, []))
                    : Denied(LibraryLifecycleStatus.OperationConflict, LibraryLifecycleCode.OperationConflict);
            LibraryLifecycleSnapshot? current = Project();
            if (current is null) return Denied(LibraryLifecycleStatus.NotFound, LibraryLifecycleCode.NotFound);
            if (current.Binding != expected.Binding || current.State != expected.FromState)
                return Denied(LibraryLifecycleStatus.VersionConflict, LibraryLifecycleCode.StaleVersion);
            LibraryLifecycleBlocker[] relevant = current.Blockers.Where(block => block.AssetId == Graph.Id
                || block.NormalizedRelativePath == current.Binding.NormalizedRelativePath).ToArray();
            if (relevant.Length > 0)
                return Task.FromResult(new LibraryLifecycleStoreResult(LibraryLifecycleStatus.Blocked, null,
                    [new(LibraryLifecycleCode.ActiveWork, relevant[0])]));
            if (current.Access != LibraryLifecycleAccess.Permitted || !current.BlockersKnown || PathUnknown)
                return Denied(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.AccessUnknown);
            if (current.PathState != LibraryLifecyclePathState.ReservedForAsset || current.PathOwnerAssetId != Graph.Id)
                return Denied(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.PathOccupied);
            if (current.ContentState == LibraryLifecycleContentState.Changed
                || expected.Request.Action == LibraryLifecycleAction.Restore && current.ContentState != LibraryLifecycleContentState.Matches)
                return Denied(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.ContentUnknown);
            Item = current with { State = expected.TargetState,
                Binding = current.Binding with { LifecycleVersion = current.Binding.LifecycleVersion + 1 } };
            var operation = new LibraryLifecycleRecordedOperation(expected, Item.Binding);
            Operations.Add(expected.Request.OperationId, operation); Applied++;
            AfterCommit?.Invoke(operation);
            LibraryLifecycleRecordedOperation acknowledgement = BadAcknowledgement
                ? operation with { ResultBinding = operation.ResultBinding with { MetadataVersion = operation.ResultBinding.MetadataVersion + 1 } }
                : operation;
            return Task.FromResult(new LibraryLifecycleStoreResult(LibraryLifecycleStatus.Committed, acknowledgement, []));
        }
        private static Task<LibraryLifecycleStoreResult> Denied(LibraryLifecycleStatus status, string code) =>
            Task.FromResult(new LibraryLifecycleStoreResult(status, null, [new(code)]));
    }
}
