namespace TraceFold.Media.Application.Comics;

/// <summary>Actual store consumer; selected-space binding is fixed for this service's lifetime.</summary>
public sealed class ComicReadingService
{
    private readonly IComicReadingStore _store;
    private readonly IComicPageSource _source;
    public ComicReadingService(IComicReadingStore store, IComicPageSource source)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(source);
        if (!store.Binding.Matches(source.Binding)) throw new ComicException(ComicErrorCode.ContextMismatch);
        _store = store; _source = source;
    }
    public ComicLibraryBinding Binding => _store.Binding;
    public Task<ComicVolumeState?> LoadAsync(Guid assetId, CancellationToken cancellationToken) =>
        _store.LoadAsync(assetId, cancellationToken);

    public async Task<ComicReadSession> OpenAsync(Guid assetId, CancellationToken cancellationToken)
    {
        ComicVolumeState volume = await _store.LoadAsync(assetId, cancellationToken)
            ?? throw new ComicException(ComicErrorCode.NotFound);
        if (volume.Status == ComicVolumeStatus.NeedsReconcile) throw new ComicException(ComicErrorCode.ReconcileRequired);
        if (volume.Status != ComicVolumeStatus.Active) throw new ComicException(ComicErrorCode.SourceChanged);
        IComicSourceSession pages = await _source.OpenSourceAsync(volume, cancellationToken);
        return new ComicReadSession(volume, pages);
    }

    public async Task<ComicWriteResult> SetCustomOrderAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedOrderVersion, IReadOnlyList<Guid> pageIds, CancellationToken cancellationToken)
    {
        pageIds = pageIds.ToArray();
        ComicWriteResult current = await CurrentAsync(assetId, expectedSourceVersionId, expectedSourceSha256, cancellationToken);
        if (!current.Applied) return current;
        ComicVolumeState volume = current.State!;
        if (!ComicVolumeState.IsPermutation(volume.SourceManifest, pageIds)) return new(ComicWriteStatus.InvalidOrder, volume);
        return await _store.SetOrderAsync(assetId, expectedSourceVersionId, expectedSourceSha256, expectedOrderVersion,
            ComicOrderKind.Custom, pageIds, cancellationToken);
    }

    public async Task<ComicWriteResult> SetNaturalOrderAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedOrderVersion, CancellationToken cancellationToken)
    {
        ComicWriteResult current = await CurrentAsync(assetId, expectedSourceVersionId, expectedSourceSha256, cancellationToken);
        if (!current.Applied) return current;
        ComicVolumeState volume = current.State!;
        return await _store.SetOrderAsync(assetId, expectedSourceVersionId, expectedSourceSha256, expectedOrderVersion,
            ComicOrderKind.Natural, volume.SourceManifest.NaturalPageIds, cancellationToken);
    }

    public async Task<ComicWriteResult> SetProgressAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedProgressVersion, Guid pageId, double pageOffset, bool completed, CancellationToken cancellationToken)
    {
        ComicWriteResult current = await CurrentAsync(assetId, expectedSourceVersionId, expectedSourceSha256, cancellationToken);
        if (!current.Applied) return current;
        ComicVolumeState volume = current.State!;
        if (!double.IsFinite(pageOffset) || pageOffset is < 0 or > 1
            || !volume.SourceManifest.Pages.Any(page => page.PageId == pageId))
            return new(ComicWriteStatus.InvalidProgress, volume);
        return await _store.SetProgressAsync(assetId, expectedSourceVersionId, expectedSourceSha256, expectedProgressVersion,
            pageId, pageOffset, completed, cancellationToken);
    }

    public async Task<ComicWriteResult> SetSourceOrderAsync(Guid assetId, Guid expectedSourceVersionId,
        string expectedSourceSha256, long expectedOrderVersion, CancellationToken cancellationToken)
    {
        ComicWriteResult current = await CurrentAsync(assetId, expectedSourceVersionId, expectedSourceSha256, cancellationToken);
        if (!current.Applied) return current;
        ComicVolumeState volume = current.State!;
        Guid[] ids = volume.SourceManifest.Pages
            .Select(page => page.PageId)
            .ToArray();
        return await _store.SetOrderAsync(assetId, expectedSourceVersionId, expectedSourceSha256, expectedOrderVersion,
            ComicOrderKind.Source, ids, cancellationToken);
    }
    public Task<ComicWriteResult> UndoAsync(Guid assetId, Guid sourceVersionId, string sha, long orderVersion,
        long historyVersion, CancellationToken cancellationToken) =>
        _store.MoveHistoryAsync(assetId, sourceVersionId, sha, orderVersion, historyVersion, false, cancellationToken);
    public Task<ComicWriteResult> RedoAsync(Guid assetId, Guid sourceVersionId, string sha, long orderVersion,
        long historyVersion, CancellationToken cancellationToken) =>
        _store.MoveHistoryAsync(assetId, sourceVersionId, sha, orderVersion, historyVersion, true, cancellationToken);
    public Task<ComicWriteResult> SaveBookmarkAsync(Guid assetId, Guid sourceVersionId, string sha, long historyVersion,
        ComicBookmark bookmark, CancellationToken cancellationToken) =>
        _store.SaveBookmarkAsync(assetId, sourceVersionId, sha, historyVersion, bookmark, cancellationToken);
    public Task<ComicWriteResult> RenameBookmarkAsync(Guid assetId, Guid sourceVersionId, string sha, long historyVersion,
        ComicBookmark expectedBookmark, string label, CancellationToken cancellationToken) =>
        _store.RenameBookmarkAsync(assetId, sourceVersionId, sha, historyVersion, expectedBookmark, label, cancellationToken);
    public Task<ComicWriteResult> DeleteBookmarkAsync(Guid assetId, Guid sourceVersionId, string sha, long historyVersion,
        Guid bookmarkId, CancellationToken cancellationToken) =>
        _store.DeleteBookmarkAsync(assetId, sourceVersionId, sha, historyVersion, bookmarkId, cancellationToken);
    public Task<ComicReconciliationFacts?> LoadReconciliationAsync(Guid assetId, Guid reconciliationId,
        CancellationToken cancellationToken) => _store.LoadReconciliationAsync(assetId, reconciliationId, cancellationToken);
    public Task<ComicWriteResult> ResolveReconciliationAsync(Guid assetId, ComicResolveRequest request,
        CancellationToken cancellationToken) => _store.ResolveReconciliationAsync(assetId, request, cancellationToken);
    public Task<ComicCandidatePage> LoadMappingCandidatesAsync(Guid assetId, Guid reconciliationId, Guid previousPageId,
        int offset, int count, CancellationToken cancellationToken) =>
        _store.LoadMappingCandidatesAsync(assetId, reconciliationId, previousPageId, offset, count, cancellationToken);
    public Task<IReadOnlyList<ComicOrderSnapshot>> LoadHistoryAsync(Guid assetId, Guid sourceVersionId,
        CancellationToken cancellationToken) => _store.LoadHistoryAsync(assetId, sourceVersionId, cancellationToken);

    private async Task<ComicWriteResult> CurrentAsync(Guid assetId, Guid versionId, string sha, CancellationToken token)
    {
        ComicVolumeState? volume = await _store.LoadAsync(assetId, token);
        if (volume is null) return new(ComicWriteStatus.NotFound, null);
        if (versionId == Guid.Empty || volume.SourceVersionId != versionId
            || volume.SourceManifest.SourceSha256 != ComicArchiveManifest.RequireSha256(sha))
            return new(ComicWriteStatus.SourceChanged, null);
        return volume.Status switch
        {
            ComicVolumeStatus.NeedsReconcile => new(ComicWriteStatus.NeedsReconcile, volume),
            ComicVolumeStatus.Active => new(ComicWriteStatus.Applied, volume),
            _ => new(ComicWriteStatus.SourceChanged, volume)
        };
    }
}
