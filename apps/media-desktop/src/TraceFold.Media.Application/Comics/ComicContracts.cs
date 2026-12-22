using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Comics;

public enum ComicOrderKind { Natural, Custom, Source }
public enum ComicVolumeStatus { Active, NeedsReconcile, SourceKindChanged, MetadataUnavailable }
public enum ComicWriteStatus { Applied, NotFound, SourceChanged, VersionConflict, InvalidOrder, InvalidProgress,
    NeedsReconcile, InvalidDecision, HistoryLimit }

public static partial class ComicErrorCode
{
    public const string OrderInvalid = "comics.order_invalid";
    public const string ProgressInvalid = "comics.progress_invalid";
    public const string VersionConflict = "comics.version_conflict";
    public const string ReconcileRequired = "comics.reconcile_required";
    public const string HistoryLimit = "comics.history_limit";
}

/// <summary>Immutable selected-space values. Construction is not an OS access grant.</summary>
public sealed class ComicLibraryBinding
{
    public ComicLibraryBinding(string databasePath, string libraryRoot)
    {
        if (!Path.IsPathFullyQualified(databasePath) || !Path.IsPathFullyQualified(libraryRoot))
            throw new ArgumentException("comics.absolute_binding_required");
        DatabasePath = Path.GetFullPath(databasePath);
        LibraryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
    }
    public string DatabasePath { get; }
    public string LibraryRoot { get; }
    public bool Matches(ComicLibraryBinding other) =>
        StringComparer.OrdinalIgnoreCase.Equals(DatabasePath, other.DatabasePath)
        && StringComparer.OrdinalIgnoreCase.Equals(LibraryRoot, other.LibraryRoot);
}

public sealed record ComicProgress(Guid? CurrentPageId, double PageOffset, bool IsCompleted, long Version);

public sealed class ComicVolumeState
{
    public ComicVolumeState(Guid assetId, string libraryRelativePath, ComicArchiveManifest manifest,
        ComicOrderKind orderKind, IEnumerable<Guid> displayPageIds, long orderVersion, ComicProgress progress,
        Guid sourceVersionId = default, long historyVersion = 0, ComicVolumeStatus status = ComicVolumeStatus.Active,
        IEnumerable<ComicBookmark>? bookmarks = null, Guid? currentOrderSnapshotId = null,
        bool canUndo = false, bool canRedo = false, ComicReconciliationFacts? pendingReconciliation = null)
        : this(assetId, libraryRelativePath, ComicSourceManifest.FromArchive(manifest), orderKind,
            displayPageIds, orderVersion, progress, sourceVersionId, historyVersion, status,
            bookmarks, currentOrderSnapshotId, canUndo, canRedo, pendingReconciliation) { }

    public ComicVolumeState(Guid assetId, string libraryRelativePath, ComicSourceManifest manifest,
        ComicOrderKind orderKind, IEnumerable<Guid> displayPageIds, long orderVersion, ComicProgress progress,
        Guid sourceVersionId = default, long historyVersion = 0, ComicVolumeStatus status = ComicVolumeStatus.Active,
        IEnumerable<ComicBookmark>? bookmarks = null, Guid? currentOrderSnapshotId = null,
        bool canUndo = false, bool canRedo = false, ComicReconciliationFacts? pendingReconciliation = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(progress);
        Guid[] order = displayPageIds.ToArray();
        if (assetId == Guid.Empty || string.IsNullOrWhiteSpace(libraryRelativePath) || orderVersion < 0
            || progress.Version < 0 || historyVersion < 0
            || orderKind is not (ComicOrderKind.Natural or ComicOrderKind.Custom or ComicOrderKind.Source)
            || !IsPermutation(manifest, order) || !double.IsFinite(progress.PageOffset)
            || progress.PageOffset is < 0 or > 1
            || (progress.CurrentPageId is Guid current && !order.Contains(current))
            || (progress.CurrentPageId is null && (progress.PageOffset != 0 || progress.IsCompleted)))
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        AssetId = assetId;
        LibraryRelativePath = libraryRelativePath;
        SourceManifest = manifest;
        OrderKind = orderKind;
        DisplayPageIds = Array.AsReadOnly(order);
        OrderVersion = orderVersion;
        Progress = progress;
        SourceVersionId = sourceVersionId;
        HistoryVersion = historyVersion;
        Status = status;
        Bookmarks = Array.AsReadOnly((bookmarks ?? []).ToArray());
        CurrentOrderSnapshotId = currentOrderSnapshotId;
        CanUndo = canUndo; CanRedo = canRedo; PendingReconciliation = pendingReconciliation;
        if (Bookmarks.Any(mark => !order.Contains(mark.PageId) || !double.IsFinite(mark.PageOffset)
            || mark.PageOffset is < 0 or > 1)) throw new ComicException(ComicErrorCode.ManifestInvalid);
    }
    public Guid AssetId { get; }
    public string LibraryRelativePath { get; }
    public ComicSourceManifest SourceManifest { get; }
    public ComicSourceKind SourceKind => SourceManifest.Kind;
    /// <summary>Compatibility projection for CBZ callers. Directory consumers use SourceManifest.</summary>
    public ComicArchiveManifest Manifest => SourceManifest.Archive
        ?? throw new ComicException(ComicErrorCode.ArchiveUnsupported);
    public ComicOrderKind OrderKind { get; }
    public ReadOnlyCollection<Guid> DisplayPageIds { get; }
    public long OrderVersion { get; }
    public ComicProgress Progress { get; }
    public Guid SourceVersionId { get; }
    public long HistoryVersion { get; }
    public ComicVolumeStatus Status { get; }
    public ReadOnlyCollection<ComicBookmark> Bookmarks { get; }
    public Guid? CurrentOrderSnapshotId { get; }
    public bool CanUndo { get; }
    public bool CanRedo { get; }
    public ComicReconciliationFacts? PendingReconciliation { get; }
    public static bool IsPermutation(ComicArchiveManifest manifest, IReadOnlyList<Guid> order) =>
        order.Count == manifest.Pages.Count && order.Distinct().Count() == order.Count
        && order.ToHashSet().SetEquals(manifest.Pages.Select(page => page.PageId));
    public static bool IsPermutation(ComicSourceManifest manifest, IReadOnlyList<Guid> order) =>
        order.Count == manifest.Pages.Count && order.Distinct().Count() == order.Count
        && order.ToHashSet().SetEquals(manifest.Pages.Select(page => page.PageId));
}

public sealed record ComicWriteResult(ComicWriteStatus Status, ComicVolumeState? State)
{
    public bool Applied => Status == ComicWriteStatus.Applied;
}

/// <summary>Implementations check asset source binding and commit each metadata mutation atomically.</summary>
public interface IComicReadingStore
{
    ComicLibraryBinding Binding { get; }
    /// <summary>Unavailable persisted metadata fails closed as SourceChanged, never reconstructed defaults.</summary>
    Task<ComicVolumeState?> LoadAsync(Guid assetId, CancellationToken cancellationToken);
    Task<ComicWriteResult> SetOrderAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256, long expectedOrderVersion,
        ComicOrderKind kind, IReadOnlyList<Guid> pageIds, CancellationToken cancellationToken);
    Task<ComicWriteResult> SetProgressAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256, long expectedProgressVersion,
        Guid pageId, double pageOffset, bool completed, CancellationToken cancellationToken);
    Task<ComicWriteResult> MoveHistoryAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedOrderVersion, long expectedHistoryVersion, bool redo, CancellationToken cancellationToken);
    Task<ComicWriteResult> SaveBookmarkAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedHistoryVersion, ComicBookmark bookmark, CancellationToken cancellationToken);
    Task<ComicWriteResult> RenameBookmarkAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedHistoryVersion, ComicBookmark expectedBookmark, string label, CancellationToken cancellationToken);
    Task<ComicWriteResult> DeleteBookmarkAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedHistoryVersion, Guid bookmarkId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ComicOrderSnapshot>> LoadHistoryAsync(Guid assetId, Guid sourceVersionId, CancellationToken cancellationToken);
    Task<ComicReconciliationFacts?> LoadReconciliationAsync(Guid assetId, Guid reconciliationId, CancellationToken cancellationToken);
    Task<ComicCandidatePage> LoadMappingCandidatesAsync(Guid assetId, Guid reconciliationId, Guid previousPageId,
        int offset, int count, CancellationToken cancellationToken);
    Task<ComicWriteResult> ResolveReconciliationAsync(Guid assetId, ComicResolveRequest request, CancellationToken cancellationToken);
}

public interface IComicPageSource
{
    ComicLibraryBinding Binding { get; }
    /// <summary>Legacy CBZ-only entry point.</summary>
    Task<IComicPageSession> OpenAsync(ComicVolumeState volume, CancellationToken cancellationToken);
    /// <summary>Common entry point. Legacy implementations can only supply CBZ sessions.</summary>
    async Task<IComicSourceSession> OpenSourceAsync(ComicVolumeState volume, CancellationToken cancellationToken)
    {
        if (volume.SourceKind != ComicSourceKind.CbzArchive)
            throw new ComicException(ComicErrorCode.SourceUnavailable);
        return ComicSourceSession.FromArchive(await OpenAsync(volume, cancellationToken), volume.SourceManifest);
    }
}

public sealed class ComicReadSession(ComicVolumeState volume, IComicSourceSession pages) : IAsyncDisposable
{
    public ComicReadSession(ComicVolumeState volume, IComicPageSession pages)
        : this(volume, ComicSourceSession.FromArchive(pages, volume.SourceManifest)) { }
    public ComicVolumeState Volume { get; } = volume;
    public IComicSourceSession Pages { get; } = pages;
    public ValueTask DisposeAsync() => Pages.DisposeAsync();
}
