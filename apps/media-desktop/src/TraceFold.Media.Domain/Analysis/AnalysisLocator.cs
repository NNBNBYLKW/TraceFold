namespace TraceFold.Media.Domain.Analysis;

public enum AnalysisLocatorKind
{
    WholeAsset,
    PageRegion,
    AudioRange,
    FaceRegion
}

/// <summary>
/// A typed location inside one immutable asset version. It carries no path,
/// lease, handle or content-read capability.
/// </summary>
public abstract record AnalysisLocator
{
    public abstract AnalysisLocatorKind Kind { get; }
}

public sealed record AnalysisWholeAssetLocator : AnalysisLocator
{
    private AnalysisWholeAssetLocator()
    {
    }

    public static AnalysisWholeAssetLocator Instance { get; } = new();

    public override AnalysisLocatorKind Kind =>
        AnalysisLocatorKind.WholeAsset;
}

/// <summary>
/// Stable page identity and top-left-origin, axis-aligned pixel rectangle.
/// Width and height are positive; edges are half-open. Current display order is
/// not a page identity.
/// </summary>
public sealed record AnalysisPageRegionLocator : AnalysisLocator
{
    public AnalysisPageRegionLocator(
        Guid pageId,
        int left,
        int top,
        int width,
        int height)
    {
        if (pageId == Guid.Empty
            || left < 0
            || top < 0
            || width <= 0
            || height <= 0
            || (long)left + width > int.MaxValue
            || (long)top + height > int.MaxValue)
        {
            throw Invalid();
        }
        PageId = pageId;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    public Guid PageId { get; }

    public int Left { get; }

    public int Top { get; }

    public int Width { get; }

    public int Height { get; }

    public override AnalysisLocatorKind Kind =>
        AnalysisLocatorKind.PageRegion;

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidLocator);
}

/// <summary>
/// Stable audio-track identity and half-open millisecond offsets from that
/// track's start. End must be greater than start.
/// </summary>
public sealed record AnalysisAudioRangeLocator : AnalysisLocator
{
    public AnalysisAudioRangeLocator(
        Guid trackId,
        long startMilliseconds,
        long endMilliseconds)
    {
        if (trackId == Guid.Empty
            || startMilliseconds < 0
            || endMilliseconds <= startMilliseconds)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidLocator);
        }
        TrackId = trackId;
        StartMilliseconds = startMilliseconds;
        EndMilliseconds = endMilliseconds;
    }

    public Guid TrackId { get; }

    public long StartMilliseconds { get; }

    public long EndMilliseconds { get; }

    public override AnalysisLocatorKind Kind =>
        AnalysisLocatorKind.AudioRange;
}

/// <summary>
/// One face region on a stable page. FaceOrdinal is zero-based within that page
/// and is only a locator component, never a real-person identity.
/// </summary>
public sealed record AnalysisFaceRegionLocator : AnalysisLocator
{
    public AnalysisFaceRegionLocator(
        Guid pageId,
        int faceOrdinal,
        int left,
        int top,
        int width,
        int height)
    {
        if (pageId == Guid.Empty
            || faceOrdinal < 0
            || left < 0
            || top < 0
            || width <= 0
            || height <= 0
            || (long)left + width > int.MaxValue
            || (long)top + height > int.MaxValue)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidLocator);
        }
        PageId = pageId;
        FaceOrdinal = faceOrdinal;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    public Guid PageId { get; }

    public int FaceOrdinal { get; }

    public int Left { get; }

    public int Top { get; }

    public int Width { get; }

    public int Height { get; }

    public override AnalysisLocatorKind Kind =>
        AnalysisLocatorKind.FaceRegion;
}
