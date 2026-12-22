using TraceFold.Media.Application.Metadata;

namespace TraceFold.Media.Application.Preview;

public sealed class MediaPreviewResolver(IPreviewPathStore store)
    : IMediaPreviewResolver, IEBookReaderPreviewDescriptorResolver
{
    public async Task<PreviewDescriptor> ResolveAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        PreviewPathRecord? registered = await store.FindAsync(owner, cancellationToken);
        if (registered is null)
        {
            throw new PreviewNotRegisteredException();
        }
        if (MediaPreviewPolicy.UnsupportedCode(registered.MediaKind)
            is { } unsupportedCode)
        {
            throw new PreviewUnsupportedException(unsupportedCode);
        }

        return new PreviewDescriptor(
            registered.MediaKind,
            registered.TrustedFullPath,
            File.Exists(registered.TrustedFullPath),
            registered.AssetId,
            registered.NormalizedRelativePath);
    }

    public async Task<PreviewDescriptor> ResolveEBookReaderAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        PreviewPathRecord? registered =
            await store.FindAsync(owner, cancellationToken);
        if (registered is null)
            throw new PreviewNotRegisteredException();
        if (registered.MediaKind != Intake.MediaKind.EBook)
        {
            throw new PreviewUnsupportedException(
                "preview.ebook_kind_required");
        }

        return new PreviewDescriptor(
            registered.MediaKind,
            registered.TrustedFullPath,
            File.Exists(registered.TrustedFullPath),
            registered.AssetId,
            registered.NormalizedRelativePath);
    }
}
