using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace TraceFold.Media.Desktop.Reading;

public interface IEBookReaderPageImageFactory
{
    Task<ImageSource> CreateAsync(
        byte[] png,
        CancellationToken cancellationToken);
}

public sealed class WinUiEBookReaderPageImageFactory
    : IEBookReaderPageImageFactory
{
    public async Task<ImageSource> CreateAsync(
        byte[] png,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(png);
        var source = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(source.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync().AsTask(cancellationToken);
                await writer.FlushAsync().AsTask(cancellationToken);
                writer.DetachStream();
            }
            source.Seek(0);
            var image = new BitmapImage();
            await image.SetSourceAsync(source).AsTask(cancellationToken);
            return image;
        }
        finally
        {
            source.Dispose();
        }
    }
}
