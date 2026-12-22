using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Audio;

/// <summary>
/// Selected-host dependencies only; constructor is inert. No path/key/binding
/// input on Create/Open. Real private admission precedes DB/source I/O.
/// </summary>
public sealed class AudioSourceAccessFactory : IAudioSourceAccessFactory, IAsyncDisposable
{
    private readonly AppDataPaths _paths;
    private readonly DirectorySettingsService _settings;
    private readonly JsonRootClaimCoordinator _coordinator;
    private readonly IRootClaimLease? _managed;
    private readonly ILegacyWriterSession? _legacy;
    private readonly IRootIdentityProbe _probe;
    private readonly object _sync = new();
    private readonly List<IAsyncDisposable> _uncertain = [];
    private bool _closing;
    private readonly LibraryLifecycleContentUseRegistry.ProducerRegistration? _lifecycleProducer;
    internal IDbContextFactory<MediaDesktopDbContext> Contexts { get; }

    public AudioSourceAccessFactory(IDbContextFactory<MediaDesktopDbContext> contexts, AppDataPaths paths,
        DirectorySettingsService settings, JsonRootClaimCoordinator coordinator,
        IRootClaimLease? managedSpaceLease = null, ILegacyWriterSession? legacyWriterSession = null,
        IRootIdentityProbe? identityProbe = null, LibraryLifecycleContentUseRegistry? lifecycleContentUses = null)
    {
        Contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _managed = managedSpaceLease; _legacy = legacyWriterSession;
        _probe = identityProbe ?? new Win32RootIdentityResolver();
        _lifecycleProducer = lifecycleContentUses?.RegisterProducer(LibraryLifecycleContentProducer.AudioPlayer, this);
    }

    public async Task<IAudioSourceAccess> CreateAsync(CancellationToken cancellationToken)
    {
        AdmittedAudioUse use = await RetainCurrentHostAsync(cancellationToken);
        AudioSpaceBinding binding = use.Binding;
        await ReleaseOrRetainAsync(new PendingAudioResources(null, use));
        return new AudioSourceAccess(this, binding);
    }

    internal async Task<AdmittedAudioUse> RetainCurrentHostAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_sync)
            if (_closing || _uncertain.Count != 0) throw new AudioException(AudioErrorCode.ReleaseUnknown);
        AdmittedAudioUse? database = null, library = null;
        try
        {
            database = _coordinator.RetainAudioUse(_paths, _managed, _legacy, null, token);
            await using (MediaDesktopDbContext context = await Contexts.CreateDbContextAsync(token))
                VerifyDatabase(context, database.DatabasePath);
            LibraryFolders? folders = await _settings.LoadAsync(token);
            if (folders is null) throw new AudioException(AudioErrorCode.ContextMismatch);
            library = _coordinator.RetainAudioUse(_paths, _managed, _legacy, folders.LibraryDirectory, token);
            RequireOpen();
            AdmittedAudioUse closing = database;
            database = null;
            await ReleaseOrRetainAsync(new PendingAudioResources(null, closing));
            AdmittedAudioUse result = library;
            library = null;
            return result;
        }
        catch (Exception primary)
        {
            var cleanup = new List<Exception>();
            foreach (AdmittedAudioUse? owned in new[] { library, database })
                if (owned is not null)
                    try { await ReleaseOrRetainAsync(new PendingAudioResources(null, owned)); }
                    catch (Exception failure) { cleanup.Add(failure); }
            if (cleanup.Count != 0)
                throw new AudioException(AudioErrorCode.ReleaseUnknown, new AggregateException(new[] { primary }.Concat(cleanup)));
            if (primary is AudioException or OperationCanceledException) throw;
            throw new AudioException(AudioErrorCode.ContextMismatch, primary);
        }
    }

    internal static void VerifyDatabase(MediaDesktopDbContext context, string expectedPath)
    {
        string actual = context.Database.GetDbConnection().DataSource;
        if (!Path.IsPathFullyQualified(actual)
            || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(actual), Path.GetFullPath(expectedPath)))
            throw new AudioException(AudioErrorCode.ContextMismatch);
    }

    private void RequireOpen()
    {
        lock (_sync) if (_closing) throw new AudioException(AudioErrorCode.Closed);
    }

    private async Task<MediaAssetRow> RowAsync(
        AdmittedAudioUse use,
        AudioAssetReference asset,
        AudioSourceVersion? verifiedContent,
        CancellationToken token)
    {
        use.RequireLive();
        await using MediaDesktopDbContext context = await Contexts.CreateDbContextAsync(token);
        VerifyDatabase(context, use.DatabasePath);
        MediaAssetRow? row = await context.MediaAssets.AsNoTracking().SingleOrDefaultAsync(item => item.Id == asset.AssetId, token);
        if (row is null || row.MediaKind != MediaKind.Audio || row.LifecycleState != LibraryLifecycleState.Active)
            throw new AudioException(AudioErrorCode.SourceUnavailable);
        if (verifiedContent is null)
        {
            if (row.MetadataVersion != asset.ExpectedMetadataVersion)
                throw new AudioException(AudioErrorCode.SourceChanged);
        }
        else if (verifiedContent.AssetId != asset.AssetId
            || verifiedContent.MetadataVersion != asset.ExpectedMetadataVersion
            || row.MetadataVersion <= verifiedContent.MetadataVersion
            || row.Size != verifiedContent.SourceLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                row.Sha256,
                verifiedContent.SourceSha256))
        {
            throw new AudioException(AudioErrorCode.SourceChanged);
        }
        return row;
    }

    private async Task<AudioSourceLease> OpenAsync(
        AudioSpaceBinding binding,
        AudioAssetReference asset,
        AudioSourceVersion? verifiedContent,
        Action<AudioSourceLease> released, Action<IAsyncDisposable> retainUnknown, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (verifiedContent is not null
            && (verifiedContent.AssetId != asset.AssetId
                || verifiedContent.MetadataVersion != asset.ExpectedMetadataVersion))
        {
            throw new AudioException(AudioErrorCode.SourceChanged);
        }
        AdmittedAudioUse? use = null;
        FileStream? file = null;
        LibraryLifecycleContentUseRegistry.ContentUse? lifecycleUse = null;
        try
        {
            use = await RetainCurrentHostAsync(token);
            if (!binding.Matches(use.Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
            MediaAssetRow row = await RowAsync(use, asset, verifiedContent, token);
            if (_lifecycleProducer is not null)
            {
                lifecycleUse = await _lifecycleProducer.AcquireForAssetAsync(row.Id, token);
                row = await RowAsync(use, asset, verifiedContent, token);
                if (lifecycleUse.LibraryRoot is not { } heldLibrary || heldLibrary.Identity != use.Library!.Identity
                    || !StringComparer.OrdinalIgnoreCase.Equals(lifecycleUse.DatabasePath, use.DatabasePath))
                    throw new AudioException(AudioErrorCode.ContextMismatch);
                if (!StringComparer.OrdinalIgnoreCase.Equals(lifecycleUse.NormalizedRelativePath?.Replace('\\', '/'),
                    row.NormalizedRelativePath.Replace('\\', '/')))
                    throw new AudioException(AudioErrorCode.SourceChanged);
                lifecycleUse.EnsureActive();
            }
            string root = use.Library!.CanonicalPath;
            if (string.IsNullOrWhiteSpace(row.RelativePath) || Path.IsPathRooted(row.RelativePath)
                || row.RelativePath.Contains(':') || row.RelativePath.Split(['/', '\\']).Any(part => part is "" or "." or ".."))
                throw new AudioException(AudioErrorCode.ContextMismatch);
            string path = ControlledPathGuard.RequireDescendant(root, Path.Combine(root, row.RelativePath));
            ControlledReparseGuard.RejectPath(root, path, includeCandidate: true);
            using (RootIdentityProbeResult parent = _probe.Probe(Path.GetDirectoryName(path)!))
            {
                if (parent.State != RootIdentityProbeState.VerifiedExistingDirectory
                    || parent.Handle is not { Snapshot.AncestryVerified: true } proof
                    || proof.Snapshot.Identity != use.Library.Identity
                        && !proof.Snapshot.AncestorIdentities.Contains(use.Library.Identity))
                    throw new AudioException(AudioErrorCode.ContextMismatch);
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new AudioException(AudioErrorCode.SourceUnavailable);
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            if (file.Length != row.Size || !file.CanSeek || !file.CanRead)
                throw new AudioException(AudioErrorCode.SourceChanged);
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
            if (!StringComparer.OrdinalIgnoreCase.Equals(hash, row.Sha256) || file.Length != row.Size)
                throw new AudioException(AudioErrorCode.SourceChanged);
            MediaAssetRow current = await RowAsync(use, asset, verifiedContent, token);
            if (current.Size != row.Size || !StringComparer.OrdinalIgnoreCase.Equals(current.Sha256, hash)
                || !StringComparer.Ordinal.Equals(current.RelativePath, row.RelativePath)
                || !StringComparer.OrdinalIgnoreCase.Equals(current.NormalizedRelativePath, row.NormalizedRelativePath))
                throw new AudioException(AudioErrorCode.SourceChanged);
            use.RequireLive();
            RequireOpen();
            file.Position = 0;
            var result = new AudioSourceLease(binding, new AudioSourceVersion(current.Id, current.MetadataVersion, hash, file.Length),
                ContentType(path), file, use, released, lifecycleUse);
            file = null; use = null; lifecycleUse = null;
            return result;
        }
        catch (Exception primary)
        {
            var pending = new PendingAudioResources(file, use, lifecycleUse);
            try { await pending.DisposeAsync(); }
            catch (Exception cleanup)
            {
                retainUnknown(pending);
                throw new AudioException(AudioErrorCode.ReleaseUnknown, new AggregateException(primary, cleanup));
            }
            if (primary is AudioException or OperationCanceledException) throw;
            throw new AudioException(AudioErrorCode.SourceUnavailable, primary);
        }
    }

    private static string? ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4", ".aac" => "audio/aac", ".wav" => "audio/wav",
        ".flac" => "audio/flac", ".ogg" or ".opus" => "audio/ogg", _ => null
    }; // Hint only, never a fabricated codec/playing observation.

    private async ValueTask ReleaseOrRetainAsync(IAsyncDisposable resource)
    {
        try { await resource.DisposeAsync(); }
        catch
        {
            lock (_sync) if (!_uncertain.Contains(resource)) _uncertain.Add(resource);
            throw;
        }
    }
    internal ValueTask ReleaseUseAsync(AdmittedAudioUse use) => ReleaseOrRetainAsync(new PendingAudioResources(null, use));
    public async ValueTask DisposeAsync()
    {
        IAsyncDisposable[] pending;
        lock (_sync) { _closing = true; pending = _uncertain.ToArray(); }
        var failures = new List<Exception>();
        foreach (IAsyncDisposable resource in pending)
            try { await resource.DisposeAsync(); lock (_sync) _uncertain.Remove(resource); }
            catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) throw new AudioException(AudioErrorCode.ReleaseUnknown, new AggregateException(failures));
        if (_lifecycleProducer is not null) await _lifecycleProducer.DisposeAsync();
    }

    private sealed class AudioSourceAccess(AudioSourceAccessFactory factory, AudioSpaceBinding binding)
        : IAudioSourceAccess, IAudioSourceAccessSameContentRebind, IAsyncDisposable
    {
        private readonly SemaphoreSlim _operations = new(1, 1);
        private readonly object _sync = new();
        private readonly HashSet<AudioSourceLease> _leases = [];
        private readonly List<IAsyncDisposable> _uncertain = [];
        private bool _closing;
        public AudioSpaceBinding Binding { get; } = binding;
        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken token) =>
            OpenCoreAsync(asset, verifiedContent: null, token);

        public Task<IAudioSourceLease> OpenSameContentAsync(
            AudioAssetReference staleAsset,
            AudioSourceVersion verifiedContent,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(staleAsset);
            ArgumentNullException.ThrowIfNull(verifiedContent);
            if (verifiedContent.AssetId != staleAsset.AssetId
                || verifiedContent.MetadataVersion
                    != staleAsset.ExpectedMetadataVersion)
            {
                return Task.FromException<IAudioSourceLease>(
                    new AudioException(AudioErrorCode.SourceChanged));
            }
            return OpenCoreAsync(staleAsset, verifiedContent, token);
        }

        private async Task<IAudioSourceLease> OpenCoreAsync(
            AudioAssetReference asset,
            AudioSourceVersion? verifiedContent,
            CancellationToken token)
        {
            await _operations.WaitAsync(token);
            try
            {
                lock (_sync)
                {
                    if (_closing) throw new AudioException(AudioErrorCode.Closed);
                    if (_uncertain.Count != 0) throw new AudioException(AudioErrorCode.ReleaseUnknown);
                }
                AudioSourceLease result = await factory.OpenAsync(
                    Binding,
                    asset,
                    verifiedContent,
                    lease => { lock (_sync) _leases.Remove(lease); },
                    resource => { lock (_sync) _uncertain.Add(resource); }, token);
                lock (_sync) _leases.Add(result);
                return result;
            }
            finally { _operations.Release(); }
        }
        public async ValueTask DisposeAsync()
        {
            await _operations.WaitAsync();
            try
            {
                IAsyncDisposable[] pending;
                lock (_sync)
                {
                    _closing = true;
                    if (_leases.Count != 0) throw new AudioException(AudioErrorCode.ReleaseUnknown);
                    pending = _uncertain.ToArray();
                }
                var failures = new List<Exception>();
                foreach (IAsyncDisposable resource in pending)
                    try { await resource.DisposeAsync(); lock (_sync) _uncertain.Remove(resource); }
                    catch (Exception error) { failures.Add(error); }
                if (failures.Count != 0) throw new AudioException(AudioErrorCode.ReleaseUnknown, new AggregateException(failures));
            }
            finally { _operations.Release(); }
        }
    }
}
