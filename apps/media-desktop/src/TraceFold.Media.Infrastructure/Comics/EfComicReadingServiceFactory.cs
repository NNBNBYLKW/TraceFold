using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Infrastructure.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>
/// Host-scoped dependencies only. The factory may be singleton; each request
/// captures one new immutable DB/library pair and never changes an existing one.
/// Constructor is inert and never opens a database or resolves a production profile.
/// </summary>
public sealed class EfComicReadingServiceFactory : IComicReadingServiceFactory, IAsyncDisposable
{
    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;
    private readonly IAppDataPathProvider _paths;
    private readonly IDirectorySettingsStore _settings;
    private readonly IComicSourceReader _reader;
    private readonly IRootIdentityProbe _identityProbe;
    private readonly ILibraryLifecycleHostGrantFactory? _grants;
    private readonly LibraryLifecycleContentUseRegistry.ProducerRegistration? _producer;
    private readonly object _sync = new();
    private readonly HashSet<IAsyncDisposable> _uncertain = new(ReferenceEqualityComparer.Instance);
    private bool _closing;
    public EfComicReadingServiceFactory(IDbContextFactory<MediaDesktopDbContext> contexts,
        IAppDataPathProvider paths, IDirectorySettingsStore settings, ICbzArchiveReader reader,
        IComicSourceReader? sourceReader = null,
        LibraryLifecycleContentUseRegistry? contentUses = null,
        ILibraryLifecycleHostGrantFactory? lifecycleGrants = null,
        IRootIdentityProbe? identityProbe = null)
    {
        _contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _identityProbe = identityProbe ?? new Win32RootIdentityResolver();
        ArgumentNullException.ThrowIfNull(reader);
        _reader = sourceReader ?? new ComicSourceReader(reader, new DirectoryComicSourceReader());
        if ((contentUses is null) != (lifecycleGrants is null))
            throw new ArgumentException("comics.lifecycle_dependencies_incomplete");
        _grants = lifecycleGrants;
        _producer = contentUses?.RegisterProducer(LibraryLifecycleContentProducer.ComicReader, this);
    }

    public async Task<ComicReadingService> CreateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync) ObjectDisposedException.ThrowIf(_closing, this);
        try
        {
            ComicLibraryBinding binding;
            if (_grants is not null)
            {
                binding = await CreateGrantedBindingAsync(_grants, cancellationToken);
            }
            else
            {
                AppDataPaths paths = _paths.GetPaths();
                LibraryFolders? folders = await _settings.LoadAsync(cancellationToken);
                if (folders is null || string.IsNullOrWhiteSpace(folders.LibraryDirectory)
                    || !Path.IsPathFullyQualified(folders.LibraryDirectory) || !Path.IsPathFullyQualified(paths.DatabasePath))
                    throw new ComicException(ComicErrorCode.ContextMismatch);
                binding = new ComicLibraryBinding(paths.DatabasePath, folders.LibraryDirectory);
                FileAttributes attributes = File.GetAttributes(binding.LibraryRoot);
                if ((attributes & FileAttributes.Directory) == 0) throw new ComicException(ComicErrorCode.ContextMismatch);
                ControlledReparseGuard.RejectPath(binding.LibraryRoot, binding.LibraryRoot, includeCandidate: true);
            }
            lock (_sync) ObjectDisposedException.ThrowIf(_closing, this);
            var content = new LibraryComicContentSource(binding, _reader, _producer, RetainUnknown, Released);
            return new ComicReadingService(new EfComicReadingStore(_contexts, binding, sourceReader: _reader,
                    contentSource: content, identityProbe: _identityProbe),
                new LibraryComicPageSource(content));
        }
        catch (ComicException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or ControlledPathException or ManagedDirectorySettingsException or DbException
            or LibraryLifecycleServiceException)
        { throw new ComicException(ComicErrorCode.ContextMismatch, error); }
    }

    private async Task<ComicLibraryBinding> CreateGrantedBindingAsync(ILibraryLifecycleHostGrantFactory factory, CancellationToken token)
    {
        ILibraryLifecycleHostGrant? grant = null;
        MediaDesktopDbContext? context = null;
        ComicLibraryBinding? binding = null;
        Exception? primary = null;
        try
        {
            grant = await factory.AcquireAsync(token);
            grant.EnsureActive();
            if (grant.LibraryRoot is not { AncestryVerified: true } library)
                throw new ComicException(ComicErrorCode.ContextMismatch);
            context = await _contexts.CreateDbContextAsync(token);
            CurrentHostLibraryLifecycleGrantFactory.VerifyContext(context, grant.DatabasePath);
            binding = new ComicLibraryBinding(grant.DatabasePath, library.CanonicalPath);
        }
        catch (Exception error) { primary = error; }
        var pending = new PendingCreation(context, grant, Released);
        try { await pending.DisposeAsync(); }
        catch (Exception cleanup)
        {
            RetainUnknown(pending);
            if (primary is null) primary = cleanup;
            else primary.Data["comics.factory_cleanup_failure"] = cleanup;
        }
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        return binding ?? throw new ComicException(ComicErrorCode.ContextMismatch);
    }

    private sealed class PendingCreation(MediaDesktopDbContext? context, ILibraryLifecycleHostGrant? grant,
        Action<IAsyncDisposable> released) : IAsyncDisposable
    {
        private MediaDesktopDbContext? _context = context;
        private ILibraryLifecycleHostGrant? _grant = grant;
        public async ValueTask DisposeAsync()
        {
            if (_context is not null) { await _context.DisposeAsync(); _context = null; }
            if (_grant is not null) { await _grant.DisposeAsync(); _grant = null; }
            released(this);
        }
    }

    private void RetainUnknown(IAsyncDisposable resource) { lock (_sync) _uncertain.Add(resource); }
    private void Released(IAsyncDisposable resource) { lock (_sync) _uncertain.Remove(resource); }
    public async ValueTask DisposeAsync()
    {
        lock (_sync) _closing = true;
        Task producerClosed = _producer is null ? Task.CompletedTask : _producer.DisposeAsync().AsTask();
        IAsyncDisposable[] pending;
        lock (_sync) pending = _uncertain.ToArray();
        var failures = new List<Exception>();
        foreach (IAsyncDisposable resource in pending)
        {
            try { await resource.DisposeAsync(); Released(resource); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count != 0) throw new ComicException(ComicErrorCode.SourceUnavailable, new AggregateException(failures));
        await producerClosed;
    }
}
