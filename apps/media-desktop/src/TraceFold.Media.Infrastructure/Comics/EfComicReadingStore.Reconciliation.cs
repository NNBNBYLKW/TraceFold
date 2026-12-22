using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Comics;

public sealed partial class EfComicReadingStore
{
    private static async Task<ComicReconciliationRow> PendingHeadAsync(MediaDesktopDbContext context,
        ComicVolumeRow volume, CancellationToken token)
    {
        // The registered-replacement CAS epoch is causal; wall-clock DateTimeOffset
        // order is neither SQLite-translatable nor a current-transition identity.
        IQueryable<ComicReconciliationRow> scope = context.ComicReconciliations.AsNoTracking()
            .Where(row => row.ComicAssetId == volume.AssetId && row.CurrentSourceVersionId == volume.ActiveSourceVersionId);
        if (await scope.AnyAsync(row => row.IngestOperationId == null || row.IngestOperation == null
            || row.IngestOperation.ReplacementAssetMetadataVersion == null, token))
            throw new ComicException(ComicErrorCode.SourceAmbiguous);
        var heads = await scope
            .Select(row => new { Record = row, TransitionVersion = row.IngestOperation == null
                ? (long?)null : row.IngestOperation.ReplacementAssetMetadataVersion })
            .OrderByDescending(item => item.TransitionVersion).Take(2).ToArrayAsync(token);
        if (heads.Length == 0) throw new ComicException(ComicErrorCode.SourceAmbiguous);
        if (heads[0].TransitionVersion is null || (heads.Length > 1
                && heads[0].TransitionVersion == heads[1].TransitionVersion)
            || heads[0].Record.CurrentSourceVersionId != volume.ActiveSourceVersionId)
            throw new ComicException(ComicErrorCode.SourceAmbiguous);
        return heads[0].Record;
    }

    public async Task<ComicReconciliationFacts?> LoadReconciliationAsync(Guid assetId, Guid reconciliationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        ComicReconciliationRow? row = await context.ComicReconciliations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == reconciliationId && item.ComicAssetId == assetId, cancellationToken);
        return row is null ? null : await ReconciliationAsync(context, row, cancellationToken);
    }

    public async Task<ComicCandidatePage> LoadMappingCandidatesAsync(Guid assetId, Guid reconciliationId,
        Guid previousPageId, int offset, int count, CancellationToken cancellationToken)
    {
        if (offset < 0 || count is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(count));
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        if (!await context.ComicReconciliations.AnyAsync(row => row.Id == reconciliationId
            && row.ComicAssetId == assetId, cancellationToken)) throw new ComicException(ComicErrorCode.NotFound);
        IQueryable<ComicPageMappingCandidateRow> query = context.ComicPageMappingCandidates.AsNoTracking()
            .Where(row => row.ReconciliationId == reconciliationId && row.PreviousPageId == previousPageId);
        int total = await query.CountAsync(cancellationToken);
        ComicPageMappingCandidateRow[] rows = await query.OrderBy(row => row.Rank).Skip(offset).Take(count)
            .ToArrayAsync(cancellationToken);
        return new(Array.AsReadOnly(rows.Select(row => new ComicMappingCandidate(row.CurrentPageId,
            row.MatchKind, row.Confidence)).ToArray()), total, offset);
    }

    private async Task<ComicReconciliationFacts> ReconciliationAsync(MediaDesktopDbContext context,
        ComicReconciliationRow row, CancellationToken token)
    {
        ComicSourceVersionRow previous = await Versions(context).SingleOrDefaultAsync(version =>
            version.Id == row.PreviousSourceVersionId && version.ComicAssetId == row.ComicAssetId, token)
            ?? throw new ComicException(ComicErrorCode.ManifestInvalid);
        if (!await context.ComicSourceVersions.AnyAsync(version => version.Id == row.CurrentSourceVersionId
            && version.ComicAssetId == row.ComicAssetId, token)) throw new ComicException(ComicErrorCode.ManifestInvalid);
        ComicPageMappingRow[] mappings = await context.ComicPageMappings.AsNoTracking().AsSplitQuery()
            .Where(mapping => mapping.ReconciliationId == row.Id).OrderBy(mapping => mapping.PreviousPageId)
            .Take(_limits.MaximumEntries + 1)
            .Include(mapping => mapping.Candidates.OrderBy(candidate => candidate.Rank).Take(4)).ToArrayAsync(token);
        if (mappings.Length > _limits.MaximumEntries) throw new ComicException(ComicErrorCode.ArchiveLimit);
        if (mappings.Sum(mapping => mapping.Candidates.Count) > MappingCandidateLimit)
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        Dictionary<Guid, int> counts = await context.ComicPageMappingCandidates.AsNoTracking()
            .Where(candidate => candidate.ReconciliationId == row.Id).GroupBy(candidate => candidate.PreviousPageId)
            .Select(group => new { Id = group.Key, Count = group.Count() }).ToDictionaryAsync(item => item.Id, item => item.Count, token);
        var facts = new List<ComicPageMappingFact>(mappings.Length);
        foreach (ComicPageMappingRow mapping in mappings)
        {
            if (mapping.PreviousSourceVersionId != row.PreviousSourceVersionId
                || mapping.CurrentSourceVersionId != row.CurrentSourceVersionId)
                throw new ComicException(ComicErrorCode.ManifestInvalid);
            int total = counts.GetValueOrDefault(mapping.PreviousPageId);
            facts.Add(new(mapping.PreviousPageId, mapping.SelectedCurrentPageId, mapping.MatchKind,
                mapping.Confidence, mapping.ReviewState, Array.AsReadOnly(mapping.Candidates.OrderBy(candidate => candidate.Rank)
                    .Select(candidate => new ComicMappingCandidate(candidate.CurrentPageId, candidate.MatchKind, candidate.Confidence)).ToArray()),
                total, mapping.CandidatesTruncated || total > mapping.Candidates.Count));
        }
        ComicRetainedBackup? backup = row.RetainedBackupRelativePath is { } path && row.RetainedBackupSize is long size
            && row.RetainedBackupSha256 is { } sha ? new(path, size, sha) : null;
        return new(row.Id, row.ComicAssetId, row.PreviousSourceVersionId, row.CurrentSourceVersionId, row.State,
            row.DecisionVersion, await VersionStateAsync(context, previous, token), facts.AsReadOnly(), backup);
    }

    public async Task<ComicWriteResult> ResolveReconciliationAsync(Guid assetId, ComicResolveRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Decisions = Array.AsReadOnly(request.Decisions.ToArray()) };
        var resources = new ReconciliationResources(RetainResolveResources, ReleaseResolveResources);
        Exception? primary = null;
        try
        {
            if (request.Mode != ComicResolveMode.Reject)
            {
                // Keep the verified current source session through the metadata transaction.
                MediaDesktopDbContext check = await ResolveContextAsync(resources, true, cancellationToken);
                MediaAssetRow asset = await check.MediaAssets.AsNoTracking().SingleOrDefaultAsync(row => row.Id == assetId, cancellationToken)
                    ?? throw new ComicException(ComicErrorCode.NotFound);
                ComicSourceVersionRow version = await Versions(check).SingleOrDefaultAsync(row => row.Id == request.CurrentSourceVersionId
                    && row.ComicAssetId == assetId, cancellationToken) ?? throw new ComicException(ComicErrorCode.NotFound);
                ComicSourceVersionState state = await VersionStateAsync(check, version, cancellationToken);
                if (state.SourceManifest is null || asset.Size != version.SourceLength
                    || !StringComparer.OrdinalIgnoreCase.Equals(asset.Sha256, version.SourceSha256)
                    || state.SourceManifest.SourceSha256 != ComicArchiveManifest.RequireSha256(request.ExpectedCurrentSourceSha256))
                    return new(ComicWriteStatus.SourceChanged, null);
                IComicSourceSession physical = _contentSource is not null
                    ? await _contentSource.OpenAsync(assetId, asset.RelativePath, state.SourceManifest, cancellationToken)
                    : await _sourceReader.OpenAsync(new(state.SourceManifest.Kind,
                        LibraryComicPageSource.ResolvePath(Binding, asset.RelativePath)), state.SourceManifest, cancellationToken);
                resources.Physical = physical;
            }
            MediaDesktopDbContext context = await ResolveContextAsync(resources, false, cancellationToken);
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            resources.Transaction = transaction;
            await VerifyLibraryAsync(context, cancellationToken);
            ComicVolumeRow? volume = await context.ComicVolumes.AsNoTracking().Include(row => row.Asset)
                .SingleOrDefaultAsync(row => row.AssetId == assetId, cancellationToken);
            if (volume is null) return new(ComicWriteStatus.NotFound, null);
            ComicVolumeState current = await StateAsync(context, volume, cancellationToken);
            ComicReconciliationRow? record = await context.ComicReconciliations.AsTracking().SingleOrDefaultAsync(
                row => row.Id == request.ReconciliationId && row.ComicAssetId == assetId, cancellationToken);
            if (record is null) return new(ComicWriteStatus.NotFound, current);
            if ((await PendingHeadAsync(context, volume, cancellationToken)).Id != record.Id)
                return new(ComicWriteStatus.VersionConflict, current);
            if (current.Status != ComicVolumeStatus.NeedsReconcile || current.SourceVersionId != request.CurrentSourceVersionId
                || record.CurrentSourceVersionId != request.CurrentSourceVersionId
                || record.PreviousSourceVersionId != request.PreviousSourceVersionId
                || current.SourceManifest.SourceSha256 != ComicArchiveManifest.RequireSha256(request.ExpectedCurrentSourceSha256)
                || record.State is not ("needsreconcile" or "dismissed")
                || record.DecisionVersion != request.ExpectedDecisionVersion || record.DecisionVersion == long.MaxValue
                || current.OrderVersion != request.ExpectedOrderVersion || current.Progress.Version != request.ExpectedProgressVersion
                || current.HistoryVersion != request.ExpectedHistoryVersion)
                return new(ComicWriteStatus.VersionConflict, current);
            ComicSourceVersionRow previous = await Versions(context).SingleOrDefaultAsync(row => row.Id == record.PreviousSourceVersionId
                && row.ComicAssetId == assetId, cancellationToken) ?? throw new ComicException(ComicErrorCode.ManifestInvalid);
            ComicSourceVersionRow target = await Versions(context).SingleAsync(row => row.Id == record.CurrentSourceVersionId
                && row.ComicAssetId == assetId, cancellationToken);
            ComicPageMappingRow[] mappingRows = await context.ComicPageMappings.AsTracking()
                .Where(row => row.ReconciliationId == record.Id).Take(_limits.MaximumEntries + 1).ToArrayAsync(cancellationToken);
            if (mappingRows.Length > _limits.MaximumEntries) throw new ComicException(ComicErrorCode.ArchiveLimit);
            Dictionary<Guid, ComicPageMappingRow> mappings = mappingRows.ToDictionary(row => row.PreviousPageId);
            Dictionary<Guid, ComicPageRow> oldPages = previous.Pages.ToDictionary(row => row.Id);
            Dictionary<Guid, ComicPageRow> newPages = target.Pages.ToDictionary(row => row.Id);
            var accepted = new Dictionary<Guid, Guid>();
            var seen = new HashSet<Guid>();
            foreach (ComicMappingDecision decision in request.Decisions)
            {
                if (!seen.Add(decision.PreviousPageId) || !mappings.TryGetValue(decision.PreviousPageId, out ComicPageMappingRow? mapping)
                    || mapping.PreviousSourceVersionId != record.PreviousSourceVersionId
                    || mapping.CurrentSourceVersionId != record.CurrentSourceVersionId)
                    return new(ComicWriteStatus.InvalidDecision, current);
                if (!decision.Accept) { mapping.ReviewState = "rejected"; mapping.SelectedCurrentPageId = null; continue; }
                if (request.Mode == ComicResolveMode.Reject || decision.CurrentPageId is not Guid pageId
                    || !oldPages.TryGetValue(decision.PreviousPageId, out ComicPageRow? oldPage)
                    || !newPages.TryGetValue(pageId, out ComicPageRow? newPage)) return new(ComicWriteStatus.InvalidDecision, current);
                bool strong = StrongContent(oldPage, newPage);
                if (!strong && !request.ConfirmWeakMappings) return new(ComicWriteStatus.InvalidDecision, current);
                mapping.SelectedCurrentPageId = pageId; mapping.ReviewState = "accepted";
                mapping.MatchKind = strong ? "exact" : "manual"; mapping.Confidence = strong ? 100 : 0;
                accepted.Add(oldPage.Id, pageId);
            }
            if (request.Mode is not (ComicResolveMode.UseNaturalOrder or ComicResolveMode.UseSourceOrder
                or ComicResolveMode.MapPreviousOrder or ComicResolveMode.Reject)) return new(ComicWriteStatus.InvalidDecision, current);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (request.Mode != ComicResolveMode.Reject)
            {
                Guid[] ids;
                ComicOrderKind kind;
                if (request.Mode == ComicResolveMode.MapPreviousOrder)
                {
                    ComicSourceVersionState oldState = await VersionStateAsync(context, previous, cancellationToken);
                    if (oldState.Issues.Count != 0) return new(ComicWriteStatus.InvalidDecision, current);
                    ComicPageRow[] oldOrder = previous.Pages.OrderBy(page => page.DisplayOrder).ToArray();
                    if (oldOrder.Length != newPages.Count || oldOrder.Any(page => !accepted.ContainsKey(page.Id)))
                        return new(ComicWriteStatus.InvalidOrder, current);
                    ids = oldOrder.Select(page => accepted[page.Id]).ToArray(); kind = ComicOrderKind.Custom;
                }
                else if (request.Mode == ComicResolveMode.UseSourceOrder)
                { ids = current.SourceManifest.Pages.Select(page => page.PageId).ToArray(); kind = ComicOrderKind.Source; }
                else { ids = current.SourceManifest.NaturalPageIds.ToArray(); kind = ComicOrderKind.Natural; }
                if (!ComicVolumeState.IsPermutation(current.SourceManifest, ids)) return new(ComicWriteStatus.InvalidOrder, current);
                if (request.TransferProgress && previous.Progress?.CurrentPageId is Guid oldCurrent
                    && !accepted.ContainsKey(oldCurrent)) return new(ComicWriteStatus.InvalidDecision, current);
                if (request.TransferProgress && previous.Progress is null) return new(ComicWriteStatus.InvalidDecision, current);
                if (request.TransferProgress && previous.Progress is { } oldProgress
                    && (!double.IsFinite(oldProgress.PageOffset) || oldProgress.PageOffset is < 0 or > 1
                        || (oldProgress.CurrentPageId is null && (oldProgress.PageOffset != 0 || oldProgress.IsCompleted))))
                    return new(ComicWriteStatus.InvalidDecision, current);
                if (request.TransferBookmarks && previous.Bookmarks.Any(mark => !accepted.ContainsKey(mark.PageId)))
                    return new(ComicWriteStatus.InvalidDecision, current);
                if (request.TransferBookmarks && previous.Bookmarks.Any(mark => !double.IsFinite(mark.PageOffset)
                    || mark.PageOffset is < 0 or > 1 || mark.Label?.Length > 256)) return new(ComicWriteStatus.InvalidDecision, current);
                if (request.TransferBookmarks && current.Bookmarks.Count + previous.Bookmarks.Count > BookmarkLimit)
                    return new(ComicWriteStatus.HistoryLimit, current);
                ComicWriteStatus order = await AppendOrderAsync(context, current, kind, ids, cancellationToken);
                if (order != ComicWriteStatus.Applied) return new(order, current);
                if (request.TransferProgress)
                {
                    if (current.Progress.Version == long.MaxValue) return new(ComicWriteStatus.VersionConflict, current);
                    ComicReadingProgressRow old = previous.Progress!;
                    Guid? currentPageId = old.CurrentPageId is Guid oldId ? accepted[oldId] : null;
                    int changed = await context.ComicReadingProgress.Where(row => row.SourceVersionId == target.Id
                            && row.ProgressVersion == request.ExpectedProgressVersion)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.CurrentPageId, currentPageId)
                            .SetProperty(row => row.PageOffset, old.PageOffset).SetProperty(row => row.IsCompleted, old.IsCompleted)
                            .SetProperty(row => row.ProgressVersion, request.ExpectedProgressVersion + 1)
                            .SetProperty(row => row.UpdatedAtUtc, now), cancellationToken);
                    if (changed != 1) return new(ComicWriteStatus.VersionConflict, current);
                }
                if (request.TransferBookmarks)
                    foreach (ComicBookmarkRow old in previous.Bookmarks)
                        context.ComicBookmarks.Add(new ComicBookmarkRow { Id = Guid.NewGuid(), SourceVersionId = target.Id,
                            PageId = accepted[old.PageId], PageOffset = old.PageOffset, Label = old.Label,
                            CreatedAtUtc = now, UpdatedAtUtc = now });
            }
            // The decision and all accepted state move together. A rejection keeps
            // the volume gated and its candidates/old states available for review.
            int decisionChanged = await context.ComicReconciliations.Where(row => row.Id == record.Id
                    && row.ComicAssetId == assetId && row.PreviousSourceVersionId == request.PreviousSourceVersionId
                    && row.CurrentSourceVersionId == request.CurrentSourceVersionId
                    && row.DecisionVersion == request.ExpectedDecisionVersion)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, request.Mode == ComicResolveMode.Reject ? "dismissed" : "accepted")
                    .SetProperty(row => row.DecisionVersion, request.ExpectedDecisionVersion + 1)
                    .SetProperty(row => row.ResolvedAtUtc, (DateTimeOffset?)now).SetProperty(row => row.UpdatedAtUtc, now), cancellationToken);
            if (decisionChanged != 1) return new(ComicWriteStatus.VersionConflict, current);
            if (request.Mode != ComicResolveMode.Reject)
            {
                int activated = await context.ComicVolumes.Where(row => row.AssetId == assetId
                        && row.ActiveSourceVersionId == request.CurrentSourceVersionId && row.VolumeState == "needsreconcile")
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.VolumeState, "active")
                        .SetProperty(row => row.UpdatedAtUtc, now), cancellationToken);
                if (activated != 1) return new(ComicWriteStatus.VersionConflict, current);
            }
            await context.SaveChangesAsync(cancellationToken);
            ComicVolumeRow fresh = await context.ComicVolumes.AsNoTracking().Include(row => row.Asset)
                .SingleAsync(row => row.AssetId == assetId, cancellationToken);
            ComicVolumeState result = await StateAsync(context, fresh, cancellationToken);
            var applied = new ComicWriteResult(ComicWriteStatus.Applied, result);
            resources.CommitStarted();
            await transaction.CommitAsync(cancellationToken);
            resources.CommitAcknowledged(applied);
            return applied;
        }
        catch (Exception error) { primary = error; throw; }
        finally
        {
            await resources.ClosePreservingFailureAsync(primary);
        }
    }

    /// <summary>
    /// One resolve's actual owned chain. A field is cleared only after that
    /// resource's DisposeAsync acknowledges success; an unknown child close
    /// leaves every remaining parent, including physical/read-use, retained.
    /// The production factory's existing owned bag retries this same instance.
    /// </summary>
    internal sealed class ReconciliationResources(Action<IAsyncDisposable> retain, Action<IAsyncDisposable> released) : IAsyncDisposable
    {
        internal const string CommitKnowledgeKey = "comics.resolve.commit_knowledge";
        internal const string CommittedResultKey = "comics.resolve.committed_result";
        internal const string CleanupFailuresKey = "comics.resolve.cleanup_failures";
        internal const string PendingResourcesKey = "comics.resolve.pending_resources";
        internal const string CloseStageKey = "comics.resolve.close_stage";
        private readonly SemaphoreSlim _close = new(1, 1);
        internal IAsyncDisposable? Transaction;
        internal IAsyncDisposable? Context;
        internal IAsyncDisposable? ValidationContext;
        internal IAsyncDisposable? Physical;
        internal string CommitKnowledge { get; private set; } = "NotAttempted";
        internal ComicWriteResult? CommittedResult { get; private set; }
        private string _closeStage = "none";

        // Resolve's creation boundary, not a general resource factory. The
        // actual EF context is handed to this owner before any connection,
        // settings or model validation can throw. Validation never disposes it.
        internal async Task<IAsyncDisposable> CreateContextBeforeValidationAsync(
            Func<CancellationToken, Task<IAsyncDisposable>> create,
            Func<IAsyncDisposable, CancellationToken, Task> validate,
            bool validationContext, CancellationToken token)
        {
            if ((validationContext ? ValidationContext : Context) is not null)
                throw new InvalidOperationException("comics.resolve.context_already_owned");
            IAsyncDisposable context = await create(token);
            if (validationContext) ValidationContext = context;
            else Context = context;
            await validate(context, token);
            return context;
        }

        internal void CommitStarted()
        {
            if (CommitKnowledge != "NotAttempted") throw new InvalidOperationException("comics.resolve.commit_already_issued");
            CommitKnowledge = "Unknown";
        }
        internal void CommitAcknowledged(ComicWriteResult result)
        {
            if (CommitKnowledge != "Unknown" || result.Status != ComicWriteStatus.Applied)
                throw new InvalidOperationException("comics.resolve.invalid_commit_acknowledgement");
            CommittedResult = result; CommitKnowledge = "Committed";
        }
        internal async ValueTask ClosePreservingFailureAsync(Exception? primary)
        {
            try { await DisposeAsync(); }
            catch (Exception cleanup)
            {
                if (primary is not null)
                {
                    Annotate(primary, [cleanup]);
                    return; // The body's original throw continues after this finally.
                }
                var failure = new ComicException(ComicErrorCode.SourceUnavailable, cleanup);
                Annotate(failure, [cleanup]);
                throw failure;
            }
            if (primary is not null) Annotate(primary, []);
        }
        private void Annotate(Exception error, IReadOnlyList<Exception> cleanup)
        {
            error.Data[CommitKnowledgeKey] = CommitKnowledge;
            if (CommittedResult is not null) error.Data[CommittedResultKey] = CommittedResult;
            error.Data[CleanupFailuresKey] = Array.AsReadOnly(cleanup.ToArray());
            error.Data[PendingResourcesKey] = Array.AsReadOnly(PendingNames());
            error.Data[CloseStageKey] = _closeStage;
        }
        private string[] PendingNames()
        {
            var names = new List<string>(4);
            if (Transaction is not null) names.Add("transaction");
            if (Context is not null) names.Add("context");
            if (ValidationContext is not null) names.Add("validation-context");
            if (Physical is not null) names.Add("physical/read-use");
            return names.ToArray();
        }
        public async ValueTask DisposeAsync()
        {
            await _close.WaitAsync(CancellationToken.None);
            try
            {
                if (Transaction is not null) { _closeStage = "transaction"; await Transaction.DisposeAsync(); Transaction = null; }
                if (Context is not null) { _closeStage = "context"; await Context.DisposeAsync(); Context = null; }
                if (ValidationContext is not null) { _closeStage = "validation-context"; await ValidationContext.DisposeAsync(); ValidationContext = null; }
                if (Physical is not null) { _closeStage = "physical/read-use"; await Physical.DisposeAsync(); Physical = null; }
                _closeStage = "closed"; released(this);
            }
            catch (Exception error) { retain(this); Annotate(error, []); throw; }
            finally { _close.Release(); }
        }
    }

    private static bool StrongContent(ComicPageRow previous, ComicPageRow current) =>
        previous.ContentSha256 is { Length: 64 } oldHash && oldHash.All(Uri.IsHexDigit)
        && current.ContentSha256 is { Length: 64 } newHash && newHash.All(Uri.IsHexDigit)
        && StringComparer.OrdinalIgnoreCase.Equals(oldHash, newHash);
}
