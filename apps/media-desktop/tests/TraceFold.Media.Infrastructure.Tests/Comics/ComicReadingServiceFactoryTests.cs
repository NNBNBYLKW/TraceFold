using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

[Trait("Effects", "OwnedComicFilesystem")]
public sealed class ComicReadingServiceFactoryTests
{
    [Fact]
    public async Task Each_create_captures_new_binding_without_mutating_prior_service_or_opening_database()
    {
        string root = ComicFixtures.DirectoryPath();
        string first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var settings = new Settings { Folders = new(first, first, first) };
        var contexts = new NeverContexts();
        var factory = new EfComicReadingServiceFactory(contexts, new Paths(root), settings, new CbzArchiveReader());
        Assert.Equal(0, settings.Loads);

        ComicReadingService old = await factory.CreateAsync(TestContext.Current.CancellationToken);
        settings.Folders = new(second, second, second);
        ComicReadingService next = await factory.CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(first, old.Binding.LibraryRoot);
        Assert.Equal(second, next.Binding.LibraryRoot);
        Assert.NotSame(old, next);
        Assert.Equal(0, contexts.Calls);
        Assert.False(File.Exists(Path.Combine(root, "comic.db")));
    }

    [Fact]
    public async Task Unconfigured_or_relative_library_is_explicitly_unavailable()
    {
        string root = ComicFixtures.DirectoryPath();
        var settings = new Settings();
        var factory = new EfComicReadingServiceFactory(new NeverContexts(), new Paths(root), settings, new CbzArchiveReader());
        ComicException empty = await Assert.ThrowsAsync<ComicException>(() => factory.CreateAsync(TestContext.Current.CancellationToken));
        settings.Folders = new("relative", "relative", "relative");
        ComicException relative = await Assert.ThrowsAsync<ComicException>(() => factory.CreateAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.ContextMismatch, empty.Code);
        Assert.Equal(ComicErrorCode.ContextMismatch, relative.Code);
    }

    [Fact]
    public async Task Explicit_create_on_uninitialized_settings_is_typed_and_preserves_cause()
    {
        string root = ComicFixtures.DirectoryPath();
        var cause = new SqliteException("fixture.settings_not_initialized", 1);
        var settings = new Settings { LoadFailure = cause };
        var factory = new EfComicReadingServiceFactory(new NeverContexts(), new Paths(root), settings, new CbzArchiveReader());

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => factory.CreateAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.ContextMismatch, failure.Code);
        Assert.Same(cause, failure.InnerException);
    }

    [Fact]
    public async Task Incomplete_lifecycle_pair_is_rejected_without_registering_a_producer()
    {
        string root = ComicFixtures.DirectoryPath();
        var contentUses = new LibraryLifecycleContentUseRegistry();
        Assert.Throws<ArgumentException>(() => new EfComicReadingServiceFactory(
            new NeverContexts(), new Paths(root), new Settings(), new CbzArchiveReader(),
            contentUses: contentUses));
        await using var contentOnlyRegistration = contentUses.RegisterProducer(
            LibraryLifecycleContentProducer.ComicReader, new object());

        var grants = new NeverGrants();
        Assert.Throws<ArgumentException>(() => new EfComicReadingServiceFactory(
            new NeverContexts(), new Paths(root), new Settings(), new CbzArchiveReader(),
            lifecycleGrants: grants));
    }

    [Fact]
    public async Task Complete_lifecycle_pair_registers_the_actual_comic_reader_producer()
    {
        string root = ComicFixtures.DirectoryPath();
        var contentUses = new LibraryLifecycleContentUseRegistry();
        await using var factory = new EfComicReadingServiceFactory(
            new NeverContexts(), new Paths(root), new Settings(), new CbzArchiveReader(),
            contentUses: contentUses, lifecycleGrants: new NeverGrants());

        LibraryLifecycleServiceException duplicate = Assert.Throws<LibraryLifecycleServiceException>(() =>
            contentUses.RegisterProducer(LibraryLifecycleContentProducer.ComicReader, new object()));

        Assert.Equal(LibraryLifecycleCode.AccessUnknown, duplicate.Code);
    }

    [Fact]
    public async Task Factory_passes_the_registered_identity_probe_to_the_store()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var probe = new CountingProbe(new Win32RootIdentityResolver());
        var settings = new Settings
        {
            Folders = new(fixture.Inbox, fixture.Library, fixture.Work)
        };
        await using var factory = new EfComicReadingServiceFactory(
            fixture.Factory, new Paths(fixture.Root), settings, new CbzArchiveReader(),
            identityProbe: probe);
        ComicReadingService service = await factory.CreateAsync(token);

        ComicVolumeState? state = await service.LoadAsync(Guid.NewGuid(), token);

        Assert.Null(state);
        Assert.True(probe.Calls > 0);
    }

    private sealed class Paths(string root) : IAppDataPathProvider
    { public AppDataPaths GetPaths() => new(root, Path.Combine(root, "comic.db"), Path.Combine(root, "logs"), Path.Combine(root, "work")); }
    private sealed class NeverGrants : ILibraryLifecycleHostGrantFactory
    {
        public ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("fixture.no_lifecycle_grant_expected");
        }
    }

    private sealed class CountingProbe(IRootIdentityProbe inner) : IRootIdentityProbe
    {
        public int Calls { get; private set; }

        public RootIdentityProbeResult Probe(string directoryPath)
        {
            Calls++;
            return inner.Probe(directoryPath);
        }
    }

    private sealed class NeverContexts : IDbContextFactory<MediaDesktopDbContext>
    {
        public int Calls { get; private set; }
        public MediaDesktopDbContext CreateDbContext() { Calls++; throw new InvalidOperationException("fixture.no_database_expected"); }
    }
    private sealed class Settings : IDirectorySettingsStore
    {
        public LibraryFolders? Folders { get; set; }
        public int Loads { get; private set; }
        public Exception? LoadFailure { get; init; }
        public Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken)
        { Loads++; if (LoadFailure is not null) throw LoadFailure; return Task.FromResult(Folders); }
        public Task SaveAsync(LibraryFolders folders, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
