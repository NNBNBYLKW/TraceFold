using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Settings;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibraryQueryServiceAudioQueueMetadataTests
{
    [Fact]
    public async Task Queue_metadata_request_is_distinct_and_bounded_before_the_store()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        var store = new RecordingStore();
        var service = new LibraryQueryService(
            store,
            new NoSettings(),
            new NeverProbe());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetAudioQueueMetadataAsync(
                [],
                cancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetAudioQueueMetadataAsync(
                Enumerable.Range(0, 513)
                    .Select(_ => Guid.NewGuid())
                    .ToArray(),
                cancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetAudioQueueMetadataAsync(
                [Guid.Empty],
                cancellationToken));

        Guid assetId = Guid.NewGuid();
        IReadOnlyList<LibraryAudioQueueMetadataDto> rows =
            await service.GetAudioQueueMetadataAsync(
                [assetId, assetId],
                cancellationToken);

        Assert.Empty(rows);
        Guid[] request = Assert.Single(store.Requests);
        Assert.Equal([assetId], request);
    }

    private sealed class RecordingStore : ILibraryQueryStore
    {
        private readonly List<Guid[]> _requests = [];

        public IReadOnlyList<Guid[]> Requests => _requests;

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<LibraryAssetDto>>([]);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = assetId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryAssetDetailsDto?>(null);
        }

        public Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>
            GetAudioQueueMetadataAsync(
                IReadOnlyCollection<Guid> assetIds,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _requests.Add(assetIds.ToArray());
            return Task.FromResult<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>([]);
        }
    }

    private sealed class NoSettings : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryFolders?>(null);
        }

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken)
        {
            _ = folders;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class NeverProbe : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string root,
            IReadOnlyList<string> paths,
            CancellationToken cancellationToken)
        {
            _ = root;
            _ = paths;
            _ = cancellationToken;
            throw new InvalidOperationException(
                "Queue metadata must not probe availability.");
        }
    }
}
