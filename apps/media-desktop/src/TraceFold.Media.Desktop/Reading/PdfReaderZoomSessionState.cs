using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Desktop.Reading;

public sealed class PdfReaderZoomSessionState
{
    private Guid? _assetId;

    public bool Observe(
        Guid? assetId,
        bool isOpen,
        EBookFormat format)
    {
        if (!isOpen
            || format != EBookFormat.Pdf
            || assetId is null)
        {
            _assetId = null;
            return false;
        }

        if (_assetId == assetId)
        {
            return false;
        }

        _assetId = assetId;
        return true;
    }
}
