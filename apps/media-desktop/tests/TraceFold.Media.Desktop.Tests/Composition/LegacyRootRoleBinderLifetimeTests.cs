using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Composition;

public sealed class LegacyRootRoleBinderLifetimeTests
{
    [Fact]
    public async Task Legacy_role_binder_is_borrowed_without_owning_disposal()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            $"tracefold-role-binder-{Guid.NewGuid():N}");
        var paths = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));
        var external = new ExternalWriterSession();
        var services = new ServiceCollection();
        services.AddSingleton<ILegacyWriterSession>(external);
        services.AddMediaInfrastructureWithPaths(paths);
        await using ServiceProvider provider =
            services.BuildServiceProvider();

        ICurrentLibraryRootRoleBinder binder =
            provider.GetRequiredService<
                ICurrentLibraryRootRoleBinder>();
        using var tokenSource =
            new CancellationTokenSource();
        const string configuredLibrary =
            @"T:\configured-library";

        await binder.BindCurrentLibraryRootAsync(
            configuredLibrary,
            tokenSource.Token);

        Assert.False(binder is IDisposable);
        Assert.False(binder is IAsyncDisposable);
        Assert.Equal(configuredLibrary, external.BoundPath);
        Assert.Equal(tokenSource.Token, external.BoundToken);
        Assert.Equal(0, external.DisposeCount);

        await provider.DisposeAsync();

        Assert.Equal(0, external.DisposeCount);
        await external.CompleteDrainAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(1, external.DrainCount);
        await external.DisposeAsync();
        Assert.Equal(1, external.DisposeCount);
    }

    private sealed class ExternalWriterSession
        : ILegacyWriterSession,
          ICurrentLibraryRootRoleBinder
    {
        public string? BoundPath { get; private set; }
        public CancellationToken BoundToken { get; private set; }
        public int DrainCount { get; private set; }
        public int DisposeCount { get; private set; }

        public WriterSessionReference Reference =>
            throw new NotSupportedException();
        public long Revision => 0;
        public IReadOnlyList<WriterRootReservation> UsedRootUnion => [];

        public ValueTask BindCurrentLibraryRootAsync(
            string configuredLibraryDirectory,
            CancellationToken cancellationToken)
        {
            BoundPath = configuredLibraryDirectory;
            BoundToken = cancellationToken;
            return ValueTask.CompletedTask;
        }

        public ValueTask CompleteDrainAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DrainCount++;
            return ValueTask.CompletedTask;
        }

        public void Dispose() => DisposeCount++;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public ValueTask ReserveExistingRootsAsync(
            IEnumerable<string> existingWriteRoots,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacyWriterUse> BeginUseAsync(
            IEnumerable<string> existingWriteRoots,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacyCreatedRootUse> CreateContainedRootAsync(
            string existingParentDirectory,
            string directoryName,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacySpaceOperation> CreateOwnedWorkRootAsync(
            LegacyWorkRootPurpose purpose,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacySpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
