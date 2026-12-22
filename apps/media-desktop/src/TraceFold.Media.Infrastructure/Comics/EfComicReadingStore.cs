using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>Per-space adapter over the shared graph; no schema or ingest publication ownership here.</summary>
public sealed partial class EfComicReadingStore : IComicReadingStore
{
    private const int HistoryLimit = 128;
    private const int BookmarkLimit = 1024;
    private const int MappingCandidateLimit = 16384;
    private const int DirectoryInventoryLimit = 4096;
    private readonly IDbContextFactory<MediaDesktopDbContext> _factory;
    private readonly CbzReadLimits _limits;
    private readonly IComicSourceReader _sourceReader;
    private readonly LibraryComicContentSource? _contentSource;
    private readonly IRootIdentityProbe _identityProbe;
    private readonly object _resolveResourcesSync = new();
    private readonly HashSet<IAsyncDisposable> _retainedResolveResources = new(ReferenceEqualityComparer.Instance);
    public EfComicReadingStore(IDbContextFactory<MediaDesktopDbContext> factory, ComicLibraryBinding binding,
        CbzReadLimits? limits = null, ICbzArchiveReader? archiveReader = null, IComicSourceReader? sourceReader = null,
        LibraryComicContentSource? contentSource = null, IRootIdentityProbe? identityProbe = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        Binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _identityProbe = identityProbe ?? new Win32RootIdentityResolver();
        _limits = limits ?? new CbzReadLimits(); _limits.Validate();
        _sourceReader = sourceReader ?? new ComicSourceReader(archiveReader ?? new CbzArchiveReader(_limits),
            new DirectoryComicSourceReader());
        _contentSource = contentSource;
    }
    public ComicLibraryBinding Binding { get; }

    private void RetainResolveResources(IAsyncDisposable resources)
    {
        lock (_resolveResourcesSync) _retainedResolveResources.Add(resources);
        _contentSource?.RetainRelatedOwnedResource(resources);
    }
    private void ReleaseResolveResources(IAsyncDisposable resources)
    {
        lock (_resolveResourcesSync) _retainedResolveResources.Remove(resources);
        _contentSource?.ReleaseRelatedOwnedResource(resources);
    }

    public async Task<ComicVolumeState?> LoadAsync(Guid assetId, CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await VerifyLibraryAsync(context, cancellationToken);
        ComicVolumeRow? row = await context.ComicVolumes.AsNoTracking().Include(volume => volume.Asset)
            .SingleOrDefaultAsync(volume => volume.AssetId == assetId, cancellationToken);
        return row is null ? null : await StateAsync(context, row, cancellationToken);
    }

    public async Task<ComicWriteResult> SetOrderAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedOrderVersion, ComicOrderKind kind, IReadOnlyList<Guid> pageIds, CancellationToken cancellationToken)
    {
        string expectedSha = ComicArchiveManifest.RequireSha256(expectedSourceSha256);
        pageIds = pageIds.ToArray();
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await VerifyLibraryAsync(context, cancellationToken);
        ComicVolumeRow? row = await context.ComicVolumes.AsNoTracking().Include(volume => volume.Asset)
            .SingleOrDefaultAsync(volume => volume.AssetId == assetId, cancellationToken);
        if (row is null) return new(ComicWriteStatus.NotFound, null);
        ComicVolumeState current = await StateAsync(context, row, cancellationToken);
        ComicWriteResult? denied = MutationGate(current, expectedSourceVersionId, expectedSha);
        if (denied is not null) return denied;
        if (current.OrderVersion != expectedOrderVersion || expectedOrderVersion == long.MaxValue)
            return new(ComicWriteStatus.VersionConflict, current);
        if (!ComicVolumeState.IsPermutation(current.SourceManifest, pageIds)
            || kind is not (ComicOrderKind.Natural or ComicOrderKind.Custom or ComicOrderKind.Source)
            || (kind == ComicOrderKind.Natural && !pageIds.SequenceEqual(current.SourceManifest.NaturalPageIds))
            || (kind == ComicOrderKind.Source && !pageIds.SequenceEqual(current.SourceManifest.Pages.Select(page => page.PageId))))
            return new(ComicWriteStatus.InvalidOrder, current);
        if (current.OrderKind == kind
            && current.DisplayPageIds.SequenceEqual(pageIds))
            return new(ComicWriteStatus.Applied, current);
        ComicWriteStatus status = await AppendOrderAsync(context, current, kind, pageIds, cancellationToken);
        if (status != ComicWriteStatus.Applied) return new(status, current);
        ComicVolumeState result = await StateAsync(context, row, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(ComicWriteStatus.Applied, result);
    }

    public async Task<ComicWriteResult> SetProgressAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256,
        long expectedProgressVersion, Guid pageId, double pageOffset, bool completed, CancellationToken cancellationToken)
    {
        string expectedSha = ComicArchiveManifest.RequireSha256(expectedSourceSha256);
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await VerifyLibraryAsync(context, cancellationToken);
        ComicVolumeRow? row = await context.ComicVolumes.AsNoTracking().Include(volume => volume.Asset)
            .SingleOrDefaultAsync(volume => volume.AssetId == assetId, cancellationToken);
        if (row is null) return new(ComicWriteStatus.NotFound, null);
        ComicVolumeState current = await StateAsync(context, row, cancellationToken);
        ComicWriteResult? denied = MutationGate(current, expectedSourceVersionId, expectedSha);
        if (denied is not null) return denied;
        if (current.Progress.Version != expectedProgressVersion || expectedProgressVersion == long.MaxValue)
            return new(ComicWriteStatus.VersionConflict, current);
        if (!double.IsFinite(pageOffset) || pageOffset is < 0 or > 1 || !current.DisplayPageIds.Contains(pageId))
            return new(ComicWriteStatus.InvalidProgress, current);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int updated = await context.ComicReadingProgress.Where(progress => progress.SourceVersionId == expectedSourceVersionId
                && progress.ProgressVersion == expectedProgressVersion
                && progress.SourceVersion.ComicAssetId == assetId && progress.SourceVersion.SourceSha256 == expectedSha)
            .ExecuteUpdateAsync(setters => setters.SetProperty(progress => progress.CurrentPageId, (Guid?)pageId)
                .SetProperty(progress => progress.PageOffset, pageOffset).SetProperty(progress => progress.IsCompleted, completed)
                .SetProperty(progress => progress.ProgressVersion, expectedProgressVersion + 1)
                .SetProperty(progress => progress.UpdatedAtUtc, now), cancellationToken);
        if (updated != 1) return new(ComicWriteStatus.VersionConflict, current);
        ComicVolumeState result = await StateAsync(context, row, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(ComicWriteStatus.Applied, result);
    }

    private async Task<MediaDesktopDbContext> ContextAsync(CancellationToken cancellationToken)
    {
        MediaDesktopDbContext context = await _factory.CreateDbContextAsync(cancellationToken);
        try
        {
            await ValidateContextAsync(context, cancellationToken);
            return context;
        }
        catch (Exception primary)
        {
            try { await context.DisposeAsync(); }
            catch (Exception cleanup) { primary.Data["comics.context_cleanup_failure"] = cleanup; }
            throw;
        }
    }

    private async Task ValidateContextAsync(MediaDesktopDbContext context, CancellationToken cancellationToken)
    {
        string connectionString = context.Database.GetConnectionString()
            ?? throw new ComicException(ComicErrorCode.ContextMismatch);
        var connection = new SqliteConnectionStringBuilder(connectionString);
        if (!Path.IsPathFullyQualified(connection.DataSource)
            || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(connection.DataSource), Binding.DatabasePath))
            throw new ComicException(ComicErrorCode.ContextMismatch);
        connection.Mode = SqliteOpenMode.ReadWrite; connection.Pooling = false;
        context.Database.SetConnectionString(connection.ToString());
        await VerifyLibraryAsync(context, cancellationToken);
    }

    private async Task<MediaDesktopDbContext> ResolveContextAsync(ReconciliationResources resources,
        bool validationContext, CancellationToken cancellationToken) =>
        (MediaDesktopDbContext)await resources.CreateContextBeforeValidationAsync(
            async token => await _factory.CreateDbContextAsync(token),
            (owned, token) => ValidateContextAsync((MediaDesktopDbContext)owned, token),
            validationContext, cancellationToken);

    private async Task VerifyLibraryAsync(MediaDesktopDbContext context, CancellationToken token)
    {
        string? library = await context.AppSettings.AsNoTracking().Where(settings => settings.Id == 1)
            .Select(settings => settings.LibraryDirectory).SingleOrDefaultAsync(token);
        if (library is null || !Path.IsPathFullyQualified(library))
            throw new ComicException(ComicErrorCode.ContextMismatch);

        using RootIdentityProbeResult configured = _identityProbe.Probe(library);
        if (configured.State != RootIdentityProbeState.VerifiedExistingDirectory
            || configured.Handle is not { Snapshot.AncestryVerified: true } configuredHandle)
            throw new ComicException(ComicErrorCode.ContextMismatch);

        using RootIdentityProbeResult bound = _identityProbe.Probe(Binding.LibraryRoot);
        if (bound.State != RootIdentityProbeState.VerifiedExistingDirectory
            || bound.Handle is not { Snapshot.AncestryVerified: true } boundHandle
            || configuredHandle.Snapshot.Identity != boundHandle.Snapshot.Identity)
            throw new ComicException(ComicErrorCode.ContextMismatch);
    }

    private IQueryable<ComicSourceVersionRow> Versions(MediaDesktopDbContext context) => context.ComicSourceVersions
        .AsNoTracking().AsSplitQuery().Include(version => version.Progress)
        .Include(version => version.Pages.OrderBy(page => page.SourceOrder).Take(_limits.MaximumEntries + 1))
        .Include(version => version.Bookmarks.OrderBy(mark => mark.Id).Take(BookmarkLimit + 1))
        .Include(version => version.SourceFiles.OrderBy(file => file.RelativePath).Take(DirectoryInventoryLimit + 1))
        .Include(version => version.SourceDirectories.OrderBy(directory => directory.RelativePath).Take(DirectoryInventoryLimit + 1));

    private async Task<ComicVolumeState> StateAsync(MediaDesktopDbContext context, ComicVolumeRow volume, CancellationToken token)
    {
        ComicVolumeStatus status = volume.VolumeState switch
        { "active" => ComicVolumeStatus.Active, "needsreconcile" => ComicVolumeStatus.NeedsReconcile,
            "sourcekindchanged" => ComicVolumeStatus.SourceKindChanged, "metadataunavailable" => ComicVolumeStatus.MetadataUnavailable,
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid) };
        // Do not load or invent missing progress/order heads for an unavailable graph.
        if (status == ComicVolumeStatus.MetadataUnavailable) throw new ComicException(ComicErrorCode.SourceChanged);
        if (volume.ActiveSourceVersionId is not Guid versionId) throw new ComicException(ComicErrorCode.ManifestInvalid);
        ComicSourceVersionRow row = await Versions(context).SingleOrDefaultAsync(
            version => version.Id == versionId && version.ComicAssetId == volume.AssetId, token)
            ?? throw new ComicException(ComicErrorCode.ManifestInvalid);
        ComicSourceVersionState version = await VersionStateAsync(context, row, token);
        if (status != ComicVolumeStatus.SourceKindChanged && (volume.Asset.MediaKind != MediaKind.Comic
            || volume.Asset.Size != row.SourceLength || !StringComparer.OrdinalIgnoreCase.Equals(volume.Asset.Sha256, row.SourceSha256)))
            throw new ComicException(ComicErrorCode.SourceChanged);
        if (version.SourceManifest is null || version.Progress is null || version.Issues.Count != 0)
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        ComicOrderSnapshotRow current = await CurrentSnapshotAsync(context, row, token);
        bool undo = await context.ComicOrderSnapshots.AnyAsync(snapshot => snapshot.SourceVersionId == row.Id
            && snapshot.Sequence < current.Sequence && snapshot.SupersededAtUtc == null, token);
        bool redo = await context.ComicOrderSnapshots.AnyAsync(snapshot => snapshot.SourceVersionId == row.Id
            && snapshot.Sequence > current.Sequence && snapshot.SupersededAtUtc == null, token);
        ComicReconciliationFacts? pending = null;
        if (status == ComicVolumeStatus.NeedsReconcile)
        {
            ComicReconciliationRow reconciliation = await PendingHeadAsync(context, volume, token);
            pending = await ReconciliationAsync(context, reconciliation, token);
        }
        return new(volume.AssetId, volume.Asset.RelativePath, version.SourceManifest, version.OrderKind,
            version.DisplayPageIds, row.OrderVersion, version.Progress, row.Id, row.HistoryVersion, status,
            version.Bookmarks, row.CurrentOrderSnapshotId, undo, redo, pending);
    }

    private async Task<ComicSourceVersionState> VersionStateAsync(MediaDesktopDbContext context,
        ComicSourceVersionRow row, CancellationToken token)
    {
        // Each navigation is capped in SQL before materialization. The extra row
        // detects truncation; files and directories share one inventory budget.
        if (row.Pages.Count > _limits.MaximumEntries || row.Bookmarks.Count > BookmarkLimit
            || row.SourceFiles.Count + (long)row.SourceDirectories.Count > DirectoryInventoryLimit)
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        long maximumJsonLength = _limits.MaximumEntries * 40L + 1024;
        string rawNul = "\0";
        var selected = row.CurrentOrderSnapshotId is Guid snapshotId
            ? await context.ComicOrderSnapshots.AsNoTracking()
                .Where(item => item.Id == snapshotId && item.SourceVersionId == row.Id && item.SupersededAtUtc == null)
                .Select(item => new
                {
                    item.Id, item.SourceVersionId, item.Sequence, item.OrderKind, item.CreatedAtUtc, item.SupersededAtUtc,
                    OverBudget = item.DisplayPageIdsJson.Length > maximumJsonLength || item.DisplayPageIdsJson.Contains(rawNul),
                    Json = item.DisplayPageIdsJson.Length <= maximumJsonLength && !item.DisplayPageIdsJson.Contains(rawNul)
                        ? item.DisplayPageIdsJson : null
                }).SingleOrDefaultAsync(token) : null;
        // SQL CASE withholds the entire rejected value; no client-side length
        // preflight or second fetch can allocate it or race the budget check.
        // SQLite length(TEXT) stops at NUL, so reject that invalid JSON form too.
        if (selected is { OverBudget: true })
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        ComicOrderSnapshotRow? snapshot = selected is null ? null : new()
        {
            Id = selected.Id, SourceVersionId = selected.SourceVersionId, Sequence = selected.Sequence,
            OrderKind = selected.OrderKind, CreatedAtUtc = selected.CreatedAtUtc, SupersededAtUtc = selected.SupersededAtUtc,
            DisplayPageIdsJson = selected.Json ?? throw new ComicException(ComicErrorCode.ManifestInvalid)
        };
        return ComicReadingStateMapper.MapVersion(row, snapshot);
    }

    private static ComicWriteResult? MutationGate(ComicVolumeState state, Guid version, string sha) =>
        version == Guid.Empty || state.SourceVersionId != version || state.SourceManifest.SourceSha256 != sha
            ? new(ComicWriteStatus.SourceChanged, null)
            : state.Status == ComicVolumeStatus.NeedsReconcile ? new(ComicWriteStatus.NeedsReconcile, state)
            : state.Status != ComicVolumeStatus.Active ? new(ComicWriteStatus.SourceChanged, state) : null;
    private async Task<ComicOrderSnapshotRow> CurrentSnapshotAsync(MediaDesktopDbContext context,
        ComicSourceVersionRow row, CancellationToken token) => await context.ComicOrderSnapshots.AsNoTracking()
        .SingleOrDefaultAsync(snapshot => snapshot.Id == row.CurrentOrderSnapshotId
            && snapshot.SourceVersionId == row.Id && snapshot.SupersededAtUtc == null, token)
        ?? throw new ComicException(ComicErrorCode.ManifestInvalid);
    private Guid[] ParseOrder(ComicOrderSnapshotRow snapshot)
    {
        if (snapshot.DisplayPageIdsJson.Length > _limits.MaximumEntries * 40L + 1024)
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        try { return JsonSerializer.Deserialize<Guid[]>(snapshot.DisplayPageIdsJson)
            ?? throw new ComicException(ComicErrorCode.ManifestInvalid); }
        catch (JsonException error) { throw new ComicException(ComicErrorCode.ManifestInvalid, error); }
    }
    private static ComicOrderKind OrderKind(string kind) => kind switch
    { "natural" => ComicOrderKind.Natural, "custom" => ComicOrderKind.Custom, "source" => ComicOrderKind.Source,
        _ => throw new ComicException(ComicErrorCode.ManifestInvalid) };
}
