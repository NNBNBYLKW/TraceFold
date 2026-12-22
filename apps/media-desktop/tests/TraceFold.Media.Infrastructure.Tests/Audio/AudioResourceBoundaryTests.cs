using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Audio;

/// <summary>Pure fake-owner/memory cleanup negatives. No native, database or source file is opened.</summary>
public sealed class AudioResourceBoundaryTests
{
    [Fact]
    public async Task Perfect_receipt_fields_on_a_fake_managed_lease_do_not_mint_a_use()
    {
        var contexts = new NoDatabase();
        var resolver = new NoNative();
        var settingsStore = new NoSettings();
        var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\owned\control", "S-1-5-21-1-2-3-1001"),
            resolver, Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var paths = new AppDataPaths(@"T:\owned\data", @"T:\owned\data\database\space.db", @"T:\owned\data\logs", @"T:\owned\data\work");
        await using var factory = new AudioSourceAccessFactory(contexts, paths,
            new DirectorySettingsService(new NoDirectory(), settingsStore), coordinator, managedSpaceLease: new FakeLease());
        Assert.Equal(0, contexts.Calls);
        AudioException error = await Assert.ThrowsAsync<AudioException>(() => factory.CreateAsync(TestContext.Current.CancellationToken));
        Assert.Equal(AudioErrorCode.ContextMismatch, error.Code);
        Assert.Equal(0, contexts.Calls);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, settingsStore.Calls);
    }

    [Fact]
    public async Task Pre_cancelled_create_preserves_its_token_before_any_native_or_db_call()
    {
        var contexts = new NoDatabase();
        var resolver = new NoNative();
        var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\owned\control", "S-1-5-21-1-2-3-1001"),
            resolver, Guid.Parse("11111111-1111-1111-1111-111111111111"));
        await using var factory = new AudioSourceAccessFactory(contexts,
            new AppDataPaths(@"T:\owned\data", @"T:\owned\data\media-desktop.db", @"T:\owned\data\logs", @"T:\owned\data\work"),
            new DirectorySettingsService(new NoDirectory(), new NoSettings()), coordinator);
        var cancelled = new CancellationToken(canceled: true); // Deliberate pre-cancel semantics, not the ordinary async-call token.
        OperationCanceledException error = await Assert.ThrowsAsync<OperationCanceledException>(() => factory.CreateAsync(cancelled));
        Assert.Equal(cancelled, error.CancellationToken);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, contexts.Calls);
    }

    [Fact]
    public async Task Unknown_stream_close_retains_the_same_resource_for_explicit_retry()
    {
        var stream = new FailFirstClose();
        var pending = new PendingAudioResources(stream, null);
        AudioException first = await Assert.ThrowsAsync<AudioException>(async () => await pending.DisposeAsync());
        Assert.Equal(AudioErrorCode.ReleaseUnknown, first.Code);
        Assert.Equal(1, stream.Attempts);
        await pending.DisposeAsync();
        Assert.Equal(2, stream.Attempts);
        Assert.False(stream.CanRead);
    }

    private sealed class NoDatabase : IDbContextFactory<MediaDesktopDbContext>
    {
        public int Calls;
        public MediaDesktopDbContext CreateDbContext() { Calls++; throw new InvalidOperationException("test.unexpected_db"); }
    }
    private sealed class NoNative : ISpaceRootIdentityResolver
    {
        public int Calls;
        public IRootIdentityHandle Resolve(string path) { Calls++; throw new InvalidOperationException("test.unexpected_native"); }
    }
    private sealed class NoSettings : IDirectorySettingsStore
    {
        public int Calls;
        public Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken)
        { Calls++; throw new InvalidOperationException("test.unexpected_settings"); }
        public Task SaveAsync(LibraryFolders folders, CancellationToken cancellationToken) => throw new InvalidOperationException("test.unexpected_settings");
    }
    private sealed class NoDirectory : IDirectoryProbe
    {
        public ValueTask<bool> ExistsAsync(string path, CancellationToken cancellationToken) => throw new InvalidOperationException("test.unexpected_fs");
        public ValueTask<bool> CanWriteAsync(string path, CancellationToken cancellationToken) => throw new InvalidOperationException("test.unexpected_fs");
    }
    private sealed class FakeLease : IRootClaimLease
    {
        public SpaceContext Context => throw new InvalidOperationException("test.receipt_should_not_be_read");
        public RootClaimLeaseReference Reference => throw new InvalidOperationException("test.receipt_should_not_be_read");
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class FailFirstClose : MemoryStream
    {
        public int Attempts;
        public override ValueTask DisposeAsync()
        {
            if (++Attempts == 1) throw new IOException("test.close_unknown");
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
