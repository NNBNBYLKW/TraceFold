namespace TraceFold.Media.Desktop.Reading;

public enum PdfReaderFitSettlementAction
{
    Settle,
    Retry
}

public static class PdfReaderZoomPolicy
{
    public const float DefaultZoom = 1f;
    public const float MinimumZoom = 0.5f;
    public const float MaximumZoom = 3f;
    public const double FitWidthToleranceDip = 1d;
    public const double FitPageToleranceDip = 1d;
    public const double ObservedZoomTolerance = 0.001d;
    public const int MaximumFitViewRequests = 2;

    private static readonly float[] KeyboardStops =
    [
        0.5f,
        0.75f,
        DefaultZoom,
        1.25f,
        1.5f,
        2f,
        2.5f,
        MaximumZoom
    ];

    public static float Clamp(float zoom) =>
        float.IsFinite(zoom)
            ? Math.Clamp(zoom, MinimumZoom, MaximumZoom)
            : DefaultZoom;

    public static float NextHigher(float current)
    {
        float normalized = Clamp(current);
        foreach (float candidate in KeyboardStops)
        {
            if (candidate > normalized + 0.001f)
                return candidate;
        }

        return MaximumZoom;
    }

    public static float NextLower(float current)
    {
        float normalized = Clamp(current);
        for (int index = KeyboardStops.Length - 1; index >= 0; index--)
        {
            float candidate = KeyboardStops[index];
            if (candidate < normalized - 0.001f)
                return candidate;
        }

        return MinimumZoom;
    }

    public static int Percentage(float zoom) =>
        (int)Math.Round(
            Clamp(zoom) * 100,
            MidpointRounding.AwayFromZero);

    public static bool TryFitWidth(
        double viewportWidth,
        double unscaledPageWidth,
        out float zoom,
        out bool boundaryReached)
    {
        zoom = DefaultZoom;
        boundaryReached = false;
        if (!double.IsFinite(viewportWidth)
            || !double.IsFinite(unscaledPageWidth)
            || viewportWidth <= FitWidthToleranceDip
            || unscaledPageWidth <= 0)
        {
            return false;
        }

        double requested = viewportWidth / unscaledPageWidth;
        if (!double.IsFinite(requested) || requested <= 0)
            return false;

        double bounded = Math.Clamp(
            requested,
            MinimumZoom,
            MaximumZoom);
        zoom = (float)bounded;
        boundaryReached = Math.Abs(requested - bounded) > 0.001d;
        return true;
    }

    public static bool DoesScaleFitWidth(
        double viewportWidth,
        double unscaledPageWidth,
        float zoom)
    {
        return double.IsFinite(viewportWidth)
            && double.IsFinite(unscaledPageWidth)
            && float.IsFinite(zoom)
            && viewportWidth > 0
            && unscaledPageWidth > 0
            && zoom >= MinimumZoom
            && zoom <= MaximumZoom
            && unscaledPageWidth * zoom
                <= viewportWidth + FitWidthToleranceDip;
    }

    public static bool IsObservedZoomAtTarget(
        double observedZoom,
        float targetZoom) =>
        double.IsFinite(observedZoom)
        && observedZoom > 0
        && float.IsFinite(targetZoom)
        && targetZoom > 0
        && Math.Abs(observedZoom - targetZoom)
            <= ObservedZoomTolerance;

    public static PdfReaderFitSettlementAction
        DecideAfterFitObservation(
            bool targetZoomObserved,
            bool geometryFits,
            int viewRequestsIssued,
            int maximumViewRequests)
    {
        if (targetZoomObserved && geometryFits)
            return PdfReaderFitSettlementAction.Settle;
        if (viewRequestsIssued >= 1
            && maximumViewRequests >= 1
            && viewRequestsIssued < maximumViewRequests)
        {
            return PdfReaderFitSettlementAction.Retry;
        }

        return PdfReaderFitSettlementAction.Settle;
    }

    public static bool TryFitPage(
        double viewportWidth,
        double viewportHeight,
        double unscaledPageWidth,
        double unscaledPageHeight,
        out float zoom,
        out bool boundaryReached)
    {
        zoom = DefaultZoom;
        boundaryReached = false;
        if (!double.IsFinite(viewportWidth)
            || !double.IsFinite(viewportHeight)
            || !double.IsFinite(unscaledPageWidth)
            || !double.IsFinite(unscaledPageHeight)
            || viewportWidth <= FitPageToleranceDip
            || viewportHeight <= FitPageToleranceDip
            || unscaledPageWidth <= 0
            || unscaledPageHeight <= 0)
        {
            return false;
        }

        double requested = Math.Min(
            viewportWidth / unscaledPageWidth,
            viewportHeight / unscaledPageHeight);
        if (!double.IsFinite(requested) || requested <= 0)
            return false;

        double bounded = Math.Clamp(
            requested,
            MinimumZoom,
            MaximumZoom);
        zoom = (float)bounded;
        boundaryReached =
            requested < MinimumZoom
            || requested > MaximumZoom;
        return true;
    }

    public static bool DoesScaleFitPage(
        double viewportWidth,
        double viewportHeight,
        double unscaledPageWidth,
        double unscaledPageHeight,
        float zoom)
    {
        return double.IsFinite(viewportWidth)
            && double.IsFinite(viewportHeight)
            && double.IsFinite(unscaledPageWidth)
            && double.IsFinite(unscaledPageHeight)
            && float.IsFinite(zoom)
            && viewportWidth > 0
            && viewportHeight > 0
            && unscaledPageWidth > 0
            && unscaledPageHeight > 0
            && zoom >= MinimumZoom
            && zoom <= MaximumZoom
            && unscaledPageWidth * zoom
                <= viewportWidth + FitPageToleranceDip
            && unscaledPageHeight * zoom
                <= viewportHeight + FitPageToleranceDip;
    }

    public static bool DoesPageBoundsFitViewport(
        double left,
        double top,
        double width,
        double height,
        double viewportWidth,
        double viewportHeight)
    {
        return double.IsFinite(left)
            && double.IsFinite(top)
            && double.IsFinite(width)
            && double.IsFinite(height)
            && double.IsFinite(viewportWidth)
            && double.IsFinite(viewportHeight)
            && width > 0
            && height > 0
            && viewportWidth > 0
            && viewportHeight > 0
            && left >= -FitPageToleranceDip
            && top >= -FitPageToleranceDip
            && left + width
                <= viewportWidth + FitPageToleranceDip
            && top + height
                <= viewportHeight + FitPageToleranceDip;
    }

    public static bool ShouldReportFitPageLimited(
        float zoom,
        bool boundaryReached,
        bool pageSizeFits) =>
        !pageSizeFits
        && boundaryReached
        && float.IsFinite(zoom)
        && zoom <= MinimumZoom + 0.001f;
}
