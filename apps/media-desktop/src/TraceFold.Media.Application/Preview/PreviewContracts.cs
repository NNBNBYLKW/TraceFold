using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Application.Preview;

public sealed record PreviewPathRecord(
    MediaKind MediaKind,
    string TrustedFullPath,
    Guid? AssetId = null,
    string? NormalizedRelativePath = null);

public sealed record PreviewDescriptor(
    MediaKind MediaKind,
    string TrustedFullPath,
    bool Exists,
    Guid? AssetId = null,
    string? NormalizedRelativePath = null);

/// <summary>
/// Owns the actual producer-minted read use through descriptor, stream and
/// native presentation lifetime. Metadata/path fields are not authority. The
/// consumer closes/joins native/file resources before DisposeAsync; an unknown
/// close retains this lease rather than pretending completion. No parent grant
/// or Root/session owner is transferred to the presentation layer.
/// </summary>
public interface IPreviewReadLease : IAsyncDisposable
{
    PreviewDescriptor Descriptor { get; }
    ILibraryLifecycleReadUse ReadUse { get; }
    void EnsureActive();
}

public sealed class PreviewNotRegisteredException : InvalidOperationException
{
    public PreviewNotRegisteredException()
        : base("No registered preview source exists for this media item.")
    {
    }
}

public sealed class PreviewUnsupportedException : NotSupportedException
{
    public PreviewUnsupportedException(string code) : base(code) { Code = code; }
    public string Code { get; }
}

public static class MediaPreviewPolicy
{
    public static bool IsSupported(MediaKind mediaKind) =>
        mediaKind is not (MediaKind.Software or MediaKind.EBook);

    public static string? UnsupportedCode(MediaKind mediaKind) =>
        mediaKind switch
        {
            MediaKind.Software => "preview.software_package_unsupported",
            MediaKind.EBook => "preview.ebook_unsupported",
            _ => null
        };
}

public interface IPreviewPathStore
{
    Task<PreviewPathRecord?> FindAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken);
}

public interface IMediaPreviewResolver
{
    Task<PreviewDescriptor> ResolveAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken);

    Task<IPreviewReadLease> ResolveWithReadUseAsync(MetadataOwner owner,
        CancellationToken cancellationToken) => Task.FromException<IPreviewReadLease>(
            new NotSupportedException("preview.held_read_use_not_supported"));

    Task<IPreviewReadLease> ResolveForEBookReaderAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken) =>
        Task.FromException<IPreviewReadLease>(
            new PreviewUnsupportedException(
                "preview.ebook_reader_channel_unavailable"));
}

public interface IEBookReaderPreviewDescriptorResolver
{
    Task<PreviewDescriptor> ResolveEBookReaderAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken);
}
