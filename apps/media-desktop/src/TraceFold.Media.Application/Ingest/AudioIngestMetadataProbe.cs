using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Storage;

namespace TraceFold.Media.Application.Ingest;

internal static class AudioIngestMetadataProbe
{
    public static async Task<AudioTechnicalMetadata?> TryReadAsync(
        MediaKind mediaKind,
        CommittedFile committed,
        LibraryFolders folders,
        IControlledMediaStorage storage,
        IMediaTool? mediaTool,
        Action<Exception>? onUnknown,
        CancellationToken cancellationToken)
    {
        if (mediaKind != MediaKind.Audio || mediaTool is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool verifiedBefore = await storage.VerifyCommittedAsync(
            folders,
            committed,
            cancellationToken);
        if (!verifiedBefore)
        {
            throw new StorageIntegrityException(
                "audio.ingest_source_changed_before_probe");
        }

        AudioTechnicalMetadata? metadata = null;
        Exception? probeFailure = null;
        try
        {
            MediaProbeResult probe = await mediaTool.ProbeAsync(
                committed.FullPath,
                cancellationToken);
            metadata = probe.AudioMetadata;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            probeFailure = error;
        }

        bool verifiedAfter = await storage.VerifyCommittedAsync(
            folders,
            committed,
            cancellationToken);
        if (!verifiedAfter)
        {
            throw new StorageIntegrityException(
                "audio.ingest_source_changed_after_probe");
        }
        if (probeFailure is not null)
        {
            onUnknown?.Invoke(probeFailure);
            return null;
        }
        return metadata;
    }
}
