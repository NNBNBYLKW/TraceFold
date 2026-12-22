namespace TraceFold.Media.Desktop.Reading;

public readonly record struct PdfReaderRotationGeometry(
    int Degrees,
    double Width,
    double Height,
    double TranslateX,
    double TranslateY);

public readonly record struct PdfReaderRotationPoint(
    double X,
    double Y);

public enum PdfReaderRotationViewStatus
{
    Invalid,
    NotAtTarget,
    AtTarget
}

public enum PdfReaderRotationCompletionAction
{
    Fail,
    Wait,
    Retry,
    Complete
}

public static class PdfReaderRotationPolicy
{
    public const double ZoomTolerance = 0.01d;
    private const double ComparisonEpsilon = 1e-9d;

    public static int Normalize(int degrees)
    {
        int normalized = degrees % 360;
        return normalized < 0
            ? normalized + 360
            : normalized;
    }

    public static int RotateRight(int degrees) =>
        Normalize(Normalize(degrees) + 90);

    public static int RotateLeft(int degrees) =>
        Normalize(Normalize(degrees) - 90);

    public static bool TryCreateGeometry(
        int degrees,
        double unrotatedWidth,
        double unrotatedHeight,
        out PdfReaderRotationGeometry geometry)
    {
        geometry = default;
        int normalized = Normalize(degrees);
        if (normalized % 90 != 0
            || !double.IsFinite(unrotatedWidth)
            || !double.IsFinite(unrotatedHeight)
            || unrotatedWidth <= 0
            || unrotatedHeight <= 0)
        {
            return false;
        }

        bool quarterTurn =
            normalized is 90 or 270;
        double width = quarterTurn
            ? unrotatedHeight
            : unrotatedWidth;
        double height = quarterTurn
            ? unrotatedWidth
            : unrotatedHeight;
        double translateX = quarterTurn
            ? (unrotatedHeight - unrotatedWidth) / 2
            : 0;
        double translateY = quarterTurn
            ? (unrotatedWidth - unrotatedHeight) / 2
            : 0;
        geometry = new(
            normalized,
            width,
            height,
            translateX,
            translateY);
        return true;
    }

    public static PdfReaderRotationPoint MapPoint(
        int degrees,
        double unrotatedWidth,
        double unrotatedHeight,
        double x,
        double y) =>
        Normalize(degrees) switch
        {
            0 => new(x, y),
            90 => new(unrotatedHeight - y, x),
            180 => new(
                unrotatedWidth - x,
                unrotatedHeight - y),
            270 => new(y, unrotatedWidth - x),
            _ => throw new ArgumentOutOfRangeException(nameof(degrees))
        };

    public static PdfReaderRotationPoint MapPointThroughLayout(
        PdfReaderRotationGeometry geometry,
        double unrotatedWidth,
        double unrotatedHeight,
        double x,
        double y)
    {
        if (!double.IsFinite(unrotatedWidth)
            || !double.IsFinite(unrotatedHeight)
            || unrotatedWidth <= 0
            || unrotatedHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(unrotatedWidth));
        }

        double centerX = unrotatedWidth / 2;
        double centerY = unrotatedHeight / 2;
        double relativeX = x - centerX;
        double relativeY = y - centerY;
        (double rotatedX, double rotatedY) =
            Normalize(geometry.Degrees) switch
            {
                0 => (relativeX, relativeY),
                90 => (-relativeY, relativeX),
                180 => (-relativeX, -relativeY),
                270 => (relativeY, -relativeX),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(geometry))
            };
        return new(
            centerX
                + rotatedX
                + geometry.TranslateX,
            centerY
                + rotatedY
                + geometry.TranslateY);
    }

    public static PdfReaderRotationViewStatus ObserveView(
        double zoomFactor,
        double horizontalOffset,
        double verticalOffset,
        double targetZoom)
    {
        if (!double.IsFinite(zoomFactor)
            || !double.IsFinite(horizontalOffset)
            || !double.IsFinite(verticalOffset)
            || !double.IsFinite(targetZoom)
            || zoomFactor <= 0
            || targetZoom <= 0)
        {
            return PdfReaderRotationViewStatus.Invalid;
        }

        bool atTarget =
            Math.Abs(zoomFactor - targetZoom)
                <= ZoomTolerance + ComparisonEpsilon
            && Math.Abs(horizontalOffset)
                <= PdfReaderZoomPolicy.FitPageToleranceDip
                    + ComparisonEpsilon
            && Math.Abs(verticalOffset)
                <= PdfReaderZoomPolicy.FitPageToleranceDip
                    + ComparisonEpsilon;
        return atTarget
            ? PdfReaderRotationViewStatus.AtTarget
            : PdfReaderRotationViewStatus.NotAtTarget;
    }

    public static PdfReaderRotationCompletionAction
        DecideAfterViewChange(
            bool changeAccepted,
            PdfReaderRotationViewStatus observation)
    {
        if (observation == PdfReaderRotationViewStatus.AtTarget)
            return PdfReaderRotationCompletionAction.Complete;
        if (!changeAccepted)
            return PdfReaderRotationCompletionAction.Fail;

        return PdfReaderRotationCompletionAction.Wait;
    }

    public static PdfReaderRotationCompletionAction
        DecideAfterSettledView(
            PdfReaderRotationViewStatus observation,
            int retryCount,
            int maximumViewRequests)
    {
        if (retryCount < 0 || maximumViewRequests < 1)
            return PdfReaderRotationCompletionAction.Fail;
        if (observation == PdfReaderRotationViewStatus.AtTarget)
            return PdfReaderRotationCompletionAction.Complete;

        return retryCount + 1 < maximumViewRequests
            ? PdfReaderRotationCompletionAction.Retry
            : PdfReaderRotationCompletionAction.Fail;
    }
}

public sealed class PdfReaderRotationRequestState
{
    private long _generation;
    private long _activeGeneration;

    public long Begin()
    {
        long generation = Interlocked.Increment(ref _generation);
        Volatile.Write(ref _activeGeneration, generation);
        return generation;
    }

    public bool IsCurrent(long generation) =>
        generation != 0
        && Volatile.Read(ref _activeGeneration) == generation;

    public bool TryComplete(long generation)
    {
        if (!IsCurrent(generation))
            return false;

        return Interlocked.CompareExchange(
                ref _activeGeneration,
                0,
                generation)
            == generation;
    }

    public bool IsCompletionCurrent(long generation) =>
        generation != 0
        && Volatile.Read(ref _generation) == generation
        && Volatile.Read(ref _activeGeneration) == 0;

    public void Cancel()
    {
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _activeGeneration, 0);
    }
}

public static class PdfReaderRotationLayoutPolicy
{
    public const int MaximumRecoveryPasses = 6;

    public static bool CanMeasure(
        bool isLoaded,
        bool isLoading,
        bool pageVisible,
        bool viewerVisible,
        bool identityCurrent) =>
        isLoaded
        && !isLoading
        && pageVisible
        && viewerVisible
        && identityCurrent;

    public static bool CanRetry(int failedPasses) =>
        failedPasses >= 0
        && failedPasses + 1 < MaximumRecoveryPasses;
}

public sealed class PdfReaderRotationLayoutRecoveryState
{
    private long _generation;

    public long Begin() =>
        Interlocked.Increment(ref _generation);

    public void Cancel() =>
        Interlocked.Increment(ref _generation);

    public bool IsCurrent(long generation) =>
        generation != 0
        && Volatile.Read(ref _generation) == generation;
}
