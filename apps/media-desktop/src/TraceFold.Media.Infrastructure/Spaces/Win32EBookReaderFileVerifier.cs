using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed class Win32EBookReaderFileVerifier :
    IEBookReaderFileVerifier
{
    public void EnsureExactRegularFile(
        FileStream stream,
        string expectedCanonicalPath)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            expectedCanonicalPath);
        Win32RootIdentityResolver.RequireExactRegularFile(
            stream,
            expectedCanonicalPath);
    }
}
