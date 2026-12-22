using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

[Trait("Effects", "OwnedComicSqliteFilesystem")]
public sealed class EfComicReadingStoreTests
{
    [Fact]
    public async Task Real_ingest_and_reopen_persist_orders_progress_bookmarks_and_undo_redo()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var archive = await ComicFixtures.ArchiveAsync(new[] { ("10.png", ComicFixtures.Png()), ("2.png", ComicFixtures.Png()) }, token);
        var committed = await fixture.PublishAsync("book.cbz", archive, token);
        EfComicReadingStore store = fixture.Store();
        ComicVolumeState initial = (await store.LoadAsync(committed.AssetId, token))!;
        Assert.Equal(ComicOrderKind.Natural, initial.OrderKind);
        Assert.False(initial.CanUndo);
        Guid page = initial.DisplayPageIds[0];
        ComicWriteResult progress = await store.SetProgressAsync(initial.AssetId, initial.SourceVersionId,
            archive.Sha, 0, page, .4, false, token);
        Assert.True(progress.Applied);
        ComicWriteResult bookmark = await store.SaveBookmarkAsync(initial.AssetId, initial.SourceVersionId,
            archive.Sha, 0, new(Guid.NewGuid(), page, .4, "kept"), token);
        Assert.True(bookmark.Applied);
        ComicVolumeState before = bookmark.State!;
        ComicWriteResult source = await store.SetOrderAsync(initial.AssetId, initial.SourceVersionId, archive.Sha,
            before.OrderVersion, ComicOrderKind.Source, initial.Manifest.Pages.Select(value => value.PageId).ToArray(), token);
        Assert.True(source.Applied);
        ComicVolumeState reloaded = (await fixture.Store().LoadAsync(initial.AssetId, token))!;
        Assert.Equal(ComicOrderKind.Source, reloaded.OrderKind);
        Assert.Equal(progress.State!.Progress, reloaded.Progress);
        Assert.Single(reloaded.Bookmarks, mark => mark.Label == "kept");
        ComicWriteResult undone = await store.MoveHistoryAsync(initial.AssetId, initial.SourceVersionId, archive.Sha,
            reloaded.OrderVersion, reloaded.HistoryVersion, false, token);
        Assert.True(undone.Applied);
        Assert.Equal(initial.Manifest.NaturalPageIds, undone.State!.DisplayPageIds);
        ComicWriteResult redone = await store.MoveHistoryAsync(initial.AssetId, initial.SourceVersionId, archive.Sha,
            undone.State.OrderVersion, undone.State.HistoryVersion, true, token);
        Assert.True(redone.Applied);
        Assert.Equal(source.State!.DisplayPageIds, redone.State!.DisplayPageIds);
        Assert.Equal(progress.State.Progress, redone.State.Progress);
        Assert.Equal(ComicWriteStatus.VersionConflict, (await store.MoveHistoryAsync(initial.AssetId,
            initial.SourceVersionId, archive.Sha, redone.State.OrderVersion, 0, false, token)).Status);
    }

    [Fact]
    public async Task Order_failure_rolls_back_pointer_pages_and_tokens_without_touching_progress()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var archive = await ComicFixtures.ArchiveAsync(new[] { ("10.png", ComicFixtures.Png()), ("2.png", ComicFixtures.Png()) }, token);
        var committed = await fixture.PublishAsync("book.cbz", archive, token);
        ComicVolumeState before = (await fixture.Store().LoadAsync(committed.AssetId, token))!;
        await using (MediaDesktopDbContext context = await fixture.Factory.CreateDbContextAsync(token))
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fixture_reject_comic_order BEFORE UPDATE OF display_order ON comic_pages
                BEGIN SELECT RAISE(ABORT, 'fixture.reject_order'); END;
                """, token);
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Store().SetOrderAsync(before.AssetId, before.SourceVersionId,
            archive.Sha, before.OrderVersion, ComicOrderKind.Source, before.Manifest.Pages.Select(page => page.PageId).ToArray(), token));
        ComicVolumeState after = (await fixture.Store().LoadAsync(before.AssetId, token))!;
        Assert.Equal(before.DisplayPageIds, after.DisplayPageIds);
        Assert.Equal(before.OrderVersion, after.OrderVersion);
        Assert.Equal(before.HistoryVersion, after.HistoryVersion);
        Assert.Equal(before.Progress, after.Progress);
    }

    [Fact]
    public async Task Source_change_is_durable_needs_reconcile_and_explicit_new_source_order_keeps_old_state()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var oldArchive = await ComicFixtures.ArchiveAsync(new[] { ("10.png", ComicFixtures.Png()), ("2.png", ComicFixtures.Png()) }, token);
        var first = await fixture.PublishAsync("book.cbz", oldArchive, token);
        ComicVolumeState old = (await fixture.Store().LoadAsync(first.AssetId, token))!;
        await fixture.Store().SetProgressAsync(old.AssetId, old.SourceVersionId, oldArchive.Sha, 0,
            old.DisplayPageIds[0], .5, false, token);
        await fixture.Store().SaveBookmarkAsync(old.AssetId, old.SourceVersionId, oldArchive.Sha, 0,
            new(Guid.NewGuid(), old.DisplayPageIds[0], .5, "old-version"), token);
        var nextArchive = await ComicFixtures.ArchiveAsync(new[] { ("3.png", ComicFixtures.Png()), ("2.png", ComicFixtures.Png()) }, token);
        await fixture.PublishAsync("book.cbz", nextArchive, token, old.AssetId);
        await using (MediaDesktopDbContext truncated = await fixture.Factory.CreateDbContextAsync(token))
            await truncated.ComicPageMappings.Where(row => row.Reconciliation.ComicAssetId == old.AssetId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.CandidatesTruncated, true), token);
        ComicVolumeState pending = (await fixture.Store().LoadAsync(old.AssetId, token))!;
        Assert.Equal(ComicVolumeStatus.NeedsReconcile, pending.Status);
        Assert.NotEqual(old.SourceVersionId, pending.SourceVersionId);
        Assert.NotNull(pending.PendingReconciliation);
        Assert.Equal(.5, pending.PendingReconciliation.Previous.Progress!.PageOffset);
        Assert.Single(pending.PendingReconciliation.Previous.Bookmarks);
        Assert.NotEmpty(pending.PendingReconciliation.Mappings);
        Assert.All(pending.PendingReconciliation.Mappings, mapping => Assert.True(mapping.CandidatesTruncated));
        var reader = new ComicReadingService(fixture.Store(), new LibraryComicPageSource(fixture.Binding, new CbzArchiveReader()));
        ComicException gated = await Assert.ThrowsAsync<ComicException>(() => reader.OpenAsync(old.AssetId, token));
        Assert.Equal(ComicErrorCode.ReconcileRequired, gated.Code);
        Assert.Equal(ComicWriteStatus.SourceChanged, (await fixture.Store().SetProgressAsync(old.AssetId,
            old.SourceVersionId, oldArchive.Sha, 1, old.DisplayPageIds[0], .8, false, token)).Status);
        ComicReconciliationFacts facts = pending.PendingReconciliation;
        var request = new ComicResolveRequest(facts.Id, facts.PreviousSourceVersionId, facts.CurrentSourceVersionId,
            nextArchive.Sha, facts.DecisionVersion, pending.OrderVersion, pending.Progress.Version,
            pending.HistoryVersion, ComicResolveMode.UseSourceOrder, [], false, false, false);
        ComicWriteResult resolved = await fixture.Store().ResolveReconciliationAsync(old.AssetId, request, token);
        Assert.True(resolved.Applied);
        Assert.Equal(ComicVolumeStatus.Active, resolved.State!.Status);
        Assert.Equal(ComicOrderKind.Source, resolved.State.OrderKind);
        Assert.Empty(resolved.State.Bookmarks);
        await using ComicReadSession open = await reader.OpenAsync(old.AssetId, token);
        await using MediaDesktopDbContext verify = await fixture.Factory.CreateDbContextAsync(token);
        Assert.Equal(.5, (await verify.ComicReadingProgress.AsNoTracking().SingleAsync(row => row.SourceVersionId == old.SourceVersionId, token)).PageOffset);
        Assert.Single(await verify.ComicBookmarks.AsNoTracking().Where(row => row.SourceVersionId == old.SourceVersionId).ToArrayAsync(token));
        Assert.Equal("accepted", (await fixture.Store().LoadReconciliationAsync(old.AssetId, facts.Id, token))!.State);
    }

    [Fact]
    public async Task Wrong_database_or_library_binding_fails_before_metadata_consumption()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture first = await ComicStoreFixture.CreateAsync(token), second = await ComicStoreFixture.CreateAsync(token);
        ComicException wrongDatabase = await Assert.ThrowsAsync<ComicException>(() =>
            new EfComicReadingStore(second.Factory, first.Binding).LoadAsync(Guid.NewGuid(), token));
        ComicException wrongLibrary = await Assert.ThrowsAsync<ComicException>(() =>
            new EfComicReadingStore(first.Factory, new(first.Binding.DatabasePath, second.Library)).LoadAsync(Guid.NewGuid(), token));
        Assert.Equal(ComicErrorCode.ContextMismatch, wrongDatabase.Code);
        Assert.Equal(ComicErrorCode.ContextMismatch, wrongLibrary.Code);
    }

    [Fact]
    public async Task Same_physical_library_through_dos_and_volume_guid_binding_is_accepted()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle resolved = resolver.Resolve(fixture.Library);
        string canonical = resolved.Snapshot.CanonicalPath;
        Assert.StartsWith(@"\\?\Volume{", canonical, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(fixture.Library, canonical, StringComparer.OrdinalIgnoreCase);
        var probe = new TrackingProbe(resolver);

        ComicVolumeState? state = await new EfComicReadingStore(fixture.Factory,
            new ComicLibraryBinding(fixture.Binding.DatabasePath, canonical),
            identityProbe: probe).LoadAsync(Guid.NewGuid(), token);

        Assert.Null(state);
        Assert.True(probe.Created > 0);
        Assert.Equal(probe.Created, probe.Disposed);
    }

    [Theory]
    [InlineData(RootIdentityProbeState.Unknown)]
    [InlineData(RootIdentityProbeState.NotFound)]
    public async Task Unverified_library_probe_fails_closed(RootIdentityProbeState state)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var probe = new ResultProbe(_ => new RootIdentityProbeResult(state,
            new SpaceClaimException("fixture.library_" + state.ToString().ToLowerInvariant())));

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() =>
            new EfComicReadingStore(fixture.Factory, fixture.Binding, identityProbe: probe)
                .LoadAsync(Guid.NewGuid(), token));

        Assert.Equal(ComicErrorCode.ContextMismatch, failure.Code);
    }

    [Fact]
    public async Task Different_physical_library_root_fails_closed_and_releases_both_handles()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture first = await ComicStoreFixture.CreateAsync(token);
        ComicStoreFixture second = await ComicStoreFixture.CreateAsync(token);
        var configuredIdentity = Identity(1);
        var boundIdentity = Identity(2);
        var probe = new ResultProbe(path => new RootIdentityProbeResult(new IdentityHandle(
            Snapshot(path, StringComparer.OrdinalIgnoreCase.Equals(path, first.Library)
                ? configuredIdentity
                : boundIdentity))));

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() =>
            new EfComicReadingStore(first.Factory,
                new ComicLibraryBinding(first.Binding.DatabasePath, second.Library),
                identityProbe: probe).LoadAsync(Guid.NewGuid(), token));

        Assert.Equal(ComicErrorCode.ContextMismatch, failure.Code);
        Assert.Equal(2, probe.Created);
        Assert.Equal(probe.Created, probe.Disposed);
    }

    [Fact]
    public async Task Metadata_unavailable_does_not_repair_missing_progress_or_order_head()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var archive = await ComicFixtures.ArchiveAsync(new[] { ("1.png", ComicFixtures.Png()) }, token);
        var published = await fixture.PublishAsync("book.cbz", archive, token);
        ComicVolumeState before = (await fixture.Store().LoadAsync(published.AssetId, token))!;
        await using (MediaDesktopDbContext damage = await fixture.Factory.CreateDbContextAsync(token))
        {
            await damage.ComicReadingProgress.Where(row => row.SourceVersionId == before.SourceVersionId).ExecuteDeleteAsync(token);
            await damage.ComicSourceVersions.Where(row => row.Id == before.SourceVersionId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.CurrentOrderSnapshotId, (Guid?)null), token);
            await damage.ComicVolumes.Where(row => row.AssetId == before.AssetId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.VolumeState, "metadataunavailable"), token);
        }

        ComicException load = await Assert.ThrowsAsync<ComicException>(() => fixture.Store().LoadAsync(before.AssetId, token));
        ComicException write = await Assert.ThrowsAsync<ComicException>(() => fixture.Store().SetOrderAsync(before.AssetId,
            before.SourceVersionId, archive.Sha, before.OrderVersion, ComicOrderKind.Source, before.DisplayPageIds, token));

        Assert.Equal(ComicErrorCode.SourceChanged, load.Code);
        Assert.Equal(ComicErrorCode.SourceChanged, write.Code);
        await using MediaDesktopDbContext verify = await fixture.Factory.CreateDbContextAsync(token);
        Assert.False(await verify.ComicReadingProgress.AnyAsync(row => row.SourceVersionId == before.SourceVersionId, token));
        Assert.Null((await verify.ComicSourceVersions.SingleAsync(row => row.Id == before.SourceVersionId, token)).CurrentOrderSnapshotId);
        Assert.Equal(before.OrderVersion, (await verify.ComicSourceVersions.SingleAsync(row => row.Id == before.SourceVersionId, token)).OrderVersion);
    }

    [Fact]
    public async Task Reactivated_target_version_does_not_accept_an_older_transition_decision()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var a = await ComicFixtures.ArchiveAsync(new[] { ("a.png", ComicFixtures.Png()) }, token);
        var b = await ComicFixtures.ArchiveAsync(new[] { ("b.png", ComicFixtures.Png()) }, token);
        var c = await ComicFixtures.ArchiveAsync(new[] { ("c.png", ComicFixtures.Png()) }, token);
        var published = await fixture.PublishAsync("book.cbz", a, token);
        await fixture.PublishAsync("book.cbz", b, token, published.AssetId);
        ComicVolumeState oldReview = (await fixture.Store().LoadAsync(published.AssetId, token))!;
        ComicReconciliationFacts old = oldReview.PendingReconciliation!;
        var stale = new ComicResolveRequest(old.Id, old.PreviousSourceVersionId, old.CurrentSourceVersionId,
            b.Sha, old.DecisionVersion, oldReview.OrderVersion, oldReview.Progress.Version, oldReview.HistoryVersion,
            ComicResolveMode.UseNaturalOrder, [], false, false, false);
        await fixture.PublishAsync("book.cbz", c, token, published.AssetId);
        await fixture.PublishAsync("book.cbz", b, token, published.AssetId);
        ComicVolumeState current = (await fixture.Store().LoadAsync(published.AssetId, token))!;

        ComicWriteResult rejected = await fixture.Store().ResolveReconciliationAsync(published.AssetId, stale, token);

        Assert.Equal(oldReview.SourceVersionId, current.SourceVersionId);
        Assert.NotEqual(old.Id, current.PendingReconciliation!.Id);
        Assert.Equal(ComicWriteStatus.VersionConflict, rejected.Status);
        Assert.Equal(ComicVolumeStatus.NeedsReconcile, (await fixture.Store().LoadAsync(published.AssetId, token))!.Status);
        Assert.Equal("needsreconcile", (await fixture.Store().LoadReconciliationAsync(published.AssetId, old.Id, token))!.State);
    }

    [Theory]
    [InlineData("missing-operation")]
    [InlineData("missing-epoch")]
    [InlineData("known-with-unknown")]
    [InlineData("tied-epoch")]
    public async Task Pending_head_requires_a_unique_nonnull_causal_epoch(string damage)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var a = await ComicFixtures.ArchiveAsync(new[] { ("a.png", ComicFixtures.Png()) }, token);
        var b = await ComicFixtures.ArchiveAsync(new[] { ("b.png", ComicFixtures.Png()) }, token);
        var first = await fixture.PublishAsync("book.cbz", a, token);
        await fixture.PublishAsync("book.cbz", b, token, first.AssetId);
        ComicVolumeState state = (await fixture.Store().LoadAsync(first.AssetId, token))!;
        Guid firstRecord = state.PendingReconciliation!.Id;
        if (damage is "tied-epoch" or "known-with-unknown")
        {
            var c = await ComicFixtures.ArchiveAsync(new[] { ("c.png", ComicFixtures.Png()) }, token);
            await fixture.PublishAsync("book.cbz", c, token, first.AssetId);
            await fixture.PublishAsync("book.cbz", b, token, first.AssetId);
            if (damage == "known-with-unknown")
            {
                var d = await ComicFixtures.ArchiveAsync(new[] { ("d.png", ComicFixtures.Png()) }, token);
                await fixture.PublishAsync("book.cbz", d, token, first.AssetId);
                await fixture.PublishAsync("book.cbz", b, token, first.AssetId);
            }
            state = (await fixture.Store().LoadAsync(first.AssetId, token))!;
        }
        await using (MediaDesktopDbContext context = await fixture.Factory.CreateDbContextAsync(token))
        {
            ComicReconciliationRow current = await context.ComicReconciliations.AsNoTracking()
                .SingleAsync(row => row.Id == state.PendingReconciliation!.Id, token);
            if (damage == "missing-operation")
                await context.ComicReconciliations.Where(row => row.Id == current.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IngestOperationId, (Guid?)null), token);
            else if (damage == "missing-epoch")
                await context.IngestOperations.Where(row => row.Id == current.IngestOperationId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReplacementAssetMetadataVersion, (long?)null), token);
            else if (damage == "known-with-unknown")
            {
                Guid? unknownOperation = await context.ComicReconciliations.Where(row => row.Id == firstRecord)
                    .Select(row => row.IngestOperationId).SingleAsync(token);
                await context.IngestOperations.Where(row => row.Id == unknownOperation)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReplacementAssetMetadataVersion, (long?)null), token);
            }
            else
            {
                long? epoch = await context.IngestOperations.Where(row => row.Id == current.IngestOperationId)
                    .Select(row => row.ReplacementAssetMetadataVersion).SingleAsync(token);
                Guid? earlierOperation = await context.ComicReconciliations.Where(row => row.Id == firstRecord)
                    .Select(row => row.IngestOperationId).SingleAsync(token);
                await context.IngestOperations.Where(row => row.Id == earlierOperation)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReplacementAssetMetadataVersion, epoch), token);
            }
        }

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => fixture.Store().LoadAsync(first.AssetId, token));

        Assert.Equal(ComicErrorCode.SourceAmbiguous, failure.Code);
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("dismissed")]
    public async Task Latest_closed_decision_is_not_ignored_in_favor_of_older_pending(string state)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var a = await ComicFixtures.ArchiveAsync(new[] { ("a.png", ComicFixtures.Png()) }, token);
        var b = await ComicFixtures.ArchiveAsync(new[] { ("b.png", ComicFixtures.Png()) }, token);
        var c = await ComicFixtures.ArchiveAsync(new[] { ("c.png", ComicFixtures.Png()) }, token);
        var published = await fixture.PublishAsync("book.cbz", a, token);
        await fixture.PublishAsync("book.cbz", b, token, published.AssetId);
        ComicVolumeState oldReview = (await fixture.Store().LoadAsync(published.AssetId, token))!;
        ComicReconciliationFacts old = oldReview.PendingReconciliation!;
        await fixture.PublishAsync("book.cbz", c, token, published.AssetId);
        await fixture.PublishAsync("book.cbz", b, token, published.AssetId);
        ComicVolumeState latest = (await fixture.Store().LoadAsync(published.AssetId, token))!;
        // Supply a closed newest decision while the volume remains gated. It is
        // still causal evidence; filtering it out must not revive the older one.
        await using (MediaDesktopDbContext context = await fixture.Factory.CreateDbContextAsync(token))
            await context.ComicReconciliations.Where(row => row.Id == latest.PendingReconciliation!.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, state), token);
        ComicVolumeState loaded = (await fixture.Store().LoadAsync(published.AssetId, token))!;
        var stale = new ComicResolveRequest(old.Id, old.PreviousSourceVersionId, old.CurrentSourceVersionId, b.Sha,
            old.DecisionVersion, oldReview.OrderVersion, oldReview.Progress.Version, oldReview.HistoryVersion,
            ComicResolveMode.UseNaturalOrder, [], false, false, false);

        ComicWriteResult result = await fixture.Store().ResolveReconciliationAsync(published.AssetId, stale, token);

        Assert.Equal(latest.PendingReconciliation!.Id, loaded.PendingReconciliation!.Id);
        Assert.Equal(state, loaded.PendingReconciliation.State);
        Assert.Equal(ComicWriteStatus.VersionConflict, result.Status);
        Assert.Equal("needsreconcile", (await fixture.Store().LoadReconciliationAsync(published.AssetId, old.Id, token))!.State);
    }

    [Fact]
    public async Task Replaying_same_committed_operation_does_not_create_a_new_transition_or_epoch()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var a = await ComicFixtures.ArchiveAsync(new[] { ("a.png", ComicFixtures.Png()) }, token);
        var b = await ComicFixtures.ArchiveAsync(new[] { ("b.png", ComicFixtures.Png()) }, token);
        var first = await fixture.PublishAsync("book.cbz", a, token);
        var replacement = await fixture.PublishAsync("book.cbz", b, token, first.AssetId);
        ComicVolumeState before = (await fixture.Store().LoadAsync(first.AssetId, token))!;
        var ingest = new EfIngestStore(fixture.Factory, new CbzArchiveReader());

        Guid replay = await ingest.CommitAssetAsync(replacement.OperationId,
            new(Path.Combine(fixture.Library, "book.cbz"), "book.cbz", b.Length, b.Sha), token);

        ComicVolumeState after = (await fixture.Store().LoadAsync(first.AssetId, token))!;
        Assert.Equal(first.AssetId, replay);
        Assert.Equal(before.PendingReconciliation!.Id, after.PendingReconciliation!.Id);
        Assert.Equal(before.SourceVersionId, after.SourceVersionId);
        Assert.Equal(before.PendingReconciliation.DecisionVersion, after.PendingReconciliation.DecisionVersion);
        await using MediaDesktopDbContext verify = await fixture.Factory.CreateDbContextAsync(token);
        Assert.Equal(1, await verify.ComicReconciliations.CountAsync(row => row.IngestOperationId == replacement.OperationId, token));
    }

    private static RootIdentity Identity(byte value) =>
        new(0x5452414345464F4C, new string((char)('A' + value), 32));

    private static RootIdentitySnapshot Snapshot(string path, RootIdentity identity) =>
        new(identity, Path.GetFullPath(path), [], true);

    private sealed class ResultProbe(Func<string, RootIdentityProbeResult> result) : IRootIdentityProbe
    {
        public int Created { get; private set; }
        public int Disposed { get; private set; }

        public RootIdentityProbeResult Probe(string directoryPath)
        {
            RootIdentityProbeResult actual = result(directoryPath);
            if (actual.Handle is null)
                return actual;

            Created++;
            return new RootIdentityProbeResult(new TrackingHandle(actual.Handle.Snapshot, () => Disposed++));
        }
    }

    private sealed class TrackingProbe(IRootIdentityProbe inner) : IRootIdentityProbe
    {
        public int Created { get; private set; }
        public int Disposed { get; private set; }

        public RootIdentityProbeResult Probe(string directoryPath)
        {
            RootIdentityProbeResult actual = inner.Probe(directoryPath);
            if (actual.Handle is null)
                return actual;

            Created++;
            return new RootIdentityProbeResult(new TrackingHandle(actual.Handle.Snapshot, () =>
            {
                actual.Handle.Dispose();
                Disposed++;
            }));
        }
    }

    private sealed class IdentityHandle(RootIdentitySnapshot snapshot) : IRootIdentityHandle
    {
        public RootIdentitySnapshot Snapshot { get; } = snapshot;
        public void Dispose()
        {
        }
    }

    private sealed class TrackingHandle(RootIdentitySnapshot snapshot, Action disposed) : IRootIdentityHandle
    {
        public RootIdentitySnapshot Snapshot { get; } = snapshot;

        public void Dispose() => disposed();
    }
}
