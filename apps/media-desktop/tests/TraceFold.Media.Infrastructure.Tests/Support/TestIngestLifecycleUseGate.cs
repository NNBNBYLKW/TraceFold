using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Tests.Support;

internal sealed class TestIngestLifecycleUseGate
    : IIngestLifecycleUseGate
{
    public ValueTask<ILibraryLifecycleReadUse> AcquireAsync(
        Guid? assetId,
        string normalizedRelativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<ILibraryLifecycleReadUse>(
            new TestUse(assetId, normalizedRelativePath));
    }

    private sealed class TestUse(
        Guid? assetId,
        string normalizedRelativePath)
        : ILibraryLifecycleReadUse
    {
        private int _disposed;

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.LegacyUnassigned,
            default,
            Guid.NewGuid());
        public Guid? AssetId => assetId;
        public string? NormalizedRelativePath =>
            normalizedRelativePath;
        public RootIdentitySnapshot DataRoot { get; } = Snapshot();
        public RootIdentitySnapshot? LibraryRoot => null;
        public string DatabasePath { get; } =
            Path.GetFullPath(
                Path.Combine(
                    Path.GetTempPath(),
                    "tracefold-ingest-test.db"));

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }

        private static RootIdentitySnapshot Snapshot() =>
            new(
                new RootIdentity(
                    1,
                    Guid.NewGuid().ToString("N")),
                Path.GetFullPath(Path.GetTempPath()),
                [],
                ancestryVerified: true);
    }
}
