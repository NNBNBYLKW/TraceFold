using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.LibraryLifecycle;

/// <summary>
/// Registers the one production ingest producer with the current Host's shared
/// content-use registry. It creates no second gate or root admission.
/// </summary>
public sealed class IngestLifecycleUseGate
    : IIngestLifecycleUseGate, IAsyncDisposable
{
    private readonly LibraryLifecycleContentUseRegistry.ProducerRegistration
        _registration;

    public IngestLifecycleUseGate(
        LibraryLifecycleContentUseRegistry registry,
        ILibraryLifecycleHostGrantFactory hostGrantFactory)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(hostGrantFactory);
        _registration = registry.RegisterProducer(
            LibraryLifecycleContentProducer.Ingest,
            this);
    }

    public async ValueTask<ILibraryLifecycleReadUse> AcquireAsync(
        Guid? assetId,
        string normalizedRelativePath,
        CancellationToken cancellationToken) =>
        assetId is Guid actualAssetId
            ? await _registration.AcquireForAssetAsync(
                actualAssetId,
                cancellationToken)
            : await _registration.AcquireAsync(
                assetId: null,
                normalizedRelativePath,
                cancellationToken);

    public ValueTask DisposeAsync() =>
        _registration.DisposeAsync();
}
