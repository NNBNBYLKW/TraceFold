namespace TraceFold.Media.Desktop.Pages;

internal readonly record struct ReadingViewportZoomApplyTicket(
    long PresentationGeneration,
    long ApplyRequestVersion,
    long IntentVersion)
{
    public bool IsCurrent(
        long presentationGeneration,
        long applyRequestVersion,
        long intentVersion) =>
        PresentationGeneration == presentationGeneration
        && ApplyRequestVersion == applyRequestVersion
        && IntentVersion == intentVersion;
}

internal static class ReadingPageViewportPosition
{
    private const double ScrollableExtentEpsilon = 1e-6;
    public const double PositionTolerance = 0.002;

    public static bool IsScrollable(double scrollableHeight) =>
        double.IsFinite(scrollableHeight)
        && scrollableHeight > ScrollableExtentEpsilon;

    public static bool ShouldEnableFitWidthForRestore(
        double pageOffset,
        double scrollableHeight,
        bool fitWidthSinglePage) =>
        ClampNormalized(pageOffset) > PositionTolerance
        && !fitWidthSinglePage
        && !IsScrollable(scrollableHeight);

    public static double ClampNormalized(double pageOffset) =>
        double.IsFinite(pageOffset)
            ? Math.Clamp(pageOffset, 0, 1)
            : 0;

    public static double Normalize(
        double verticalOffset,
        double scrollableHeight)
    {
        if (!IsScrollable(scrollableHeight)
            || !double.IsFinite(verticalOffset))
        {
            return 0;
        }

        return Math.Clamp(
            verticalOffset / scrollableHeight,
            0,
            1);
    }

    public static double ToVerticalOffset(
        double pageOffset,
        double scrollableHeight)
    {
        if (!IsScrollable(scrollableHeight))
        {
            return 0;
        }

        return ClampNormalized(pageOffset)
            * scrollableHeight;
    }

    public static bool TryGetUniformContentBounds(
        double elementLeft,
        double elementTop,
        double elementWidth,
        double elementHeight,
        double pixelWidth,
        double pixelHeight,
        out double contentLeft,
        out double contentTop,
        out double contentWidth,
        out double contentHeight)
    {
        contentLeft = 0;
        contentTop = 0;
        contentWidth = 0;
        contentHeight = 0;
        if (!double.IsFinite(elementLeft)
            || !double.IsFinite(elementTop)
            || !double.IsFinite(elementWidth)
            || !double.IsFinite(elementHeight)
            || !double.IsFinite(pixelWidth)
            || !double.IsFinite(pixelHeight)
            || elementWidth <= ScrollableExtentEpsilon
            || elementHeight <= ScrollableExtentEpsilon
            || pixelWidth <= ScrollableExtentEpsilon
            || pixelHeight <= ScrollableExtentEpsilon)
        {
            return false;
        }

        double scale = Math.Min(
            elementWidth / pixelWidth,
            elementHeight / pixelHeight);
        contentWidth = pixelWidth * scale;
        contentHeight = pixelHeight * scale;
        if (!double.IsFinite(contentWidth)
            || !double.IsFinite(contentHeight)
            || contentWidth <= ScrollableExtentEpsilon
            || contentHeight <= ScrollableExtentEpsilon)
        {
            return false;
        }

        contentLeft =
            elementLeft + (elementWidth - contentWidth) / 2;
        contentTop =
            elementTop + (elementHeight - contentHeight) / 2;
        return double.IsFinite(contentLeft)
            && double.IsFinite(contentTop);
    }

    public static bool TryResolveContinuousPageTarget(
        double contentTopInViewport,
        double contentHeight,
        double viewportHeight,
        double currentVerticalOffset,
        double documentScrollableHeight,
        double pageOffset,
        out double targetVerticalOffset,
        out double localScrollableHeight)
    {
        targetVerticalOffset = 0;
        localScrollableHeight = 0;
        if (!double.IsFinite(contentTopInViewport)
            || !double.IsFinite(contentHeight)
            || !double.IsFinite(viewportHeight)
            || !double.IsFinite(currentVerticalOffset)
            || !double.IsFinite(documentScrollableHeight)
            || contentHeight <= ScrollableExtentEpsilon
            || viewportHeight <= ScrollableExtentEpsilon
            || currentVerticalOffset < 0
            || documentScrollableHeight < 0)
        {
            return false;
        }

        double normalized = ClampNormalized(pageOffset);
        localScrollableHeight = Math.Max(
            0,
            contentHeight - viewportHeight);
        if (normalized > PositionTolerance
            && !IsScrollable(localScrollableHeight))
        {
            return false;
        }

        double unclamped =
            currentVerticalOffset
            + contentTopInViewport
            + normalized * localScrollableHeight;
        if (!double.IsFinite(unclamped))
        {
            return false;
        }

        targetVerticalOffset = Math.Clamp(
            unclamped,
            0,
            documentScrollableHeight);
        return true;
    }

    public static double NormalizeContinuousPageOffset(
        double contentTopInViewport,
        double contentHeight,
        double viewportHeight)
    {
        if (!double.IsFinite(contentTopInViewport)
            || !double.IsFinite(contentHeight)
            || !double.IsFinite(viewportHeight)
            || contentHeight <= ScrollableExtentEpsilon
            || viewportHeight <= ScrollableExtentEpsilon)
        {
            return 0;
        }

        double localScrollableHeight = Math.Max(
            0,
            contentHeight - viewportHeight);
        if (!IsScrollable(localScrollableHeight))
        {
            return 0;
        }

        return ClampNormalized(
            -contentTopInViewport / localScrollableHeight);
    }

    public static bool TryNormalizeContinuousVisiblePageOffset(
        double contentLeft,
        double contentTop,
        double contentWidth,
        double contentHeight,
        double viewportWidth,
        double viewportHeight,
        out double pageOffset)
    {
        pageOffset = 0;
        if (!double.IsFinite(contentLeft)
            || !double.IsFinite(contentTop)
            || !double.IsFinite(contentWidth)
            || !double.IsFinite(contentHeight)
            || !double.IsFinite(viewportWidth)
            || !double.IsFinite(viewportHeight)
            || contentWidth <= ScrollableExtentEpsilon
            || contentHeight <= ScrollableExtentEpsilon
            || viewportWidth <= ScrollableExtentEpsilon
            || viewportHeight <= ScrollableExtentEpsilon)
        {
            return false;
        }

        double visibleWidth = Math.Min(
            contentLeft + contentWidth,
            viewportWidth)
            - Math.Max(contentLeft, 0);
        double visibleHeight = Math.Min(
            contentTop + contentHeight,
            viewportHeight)
            - Math.Max(contentTop, 0);
        if (!double.IsFinite(visibleWidth)
            || !double.IsFinite(visibleHeight)
            || visibleWidth <= ScrollableExtentEpsilon
            || visibleHeight <= ScrollableExtentEpsilon)
        {
            return false;
        }

        double localScrollableHeight = Math.Max(
            0,
            contentHeight - viewportHeight);
        pageOffset = IsScrollable(localScrollableHeight)
            ? ClampNormalized(
                -contentTop / localScrollableHeight)
            : 0;
        return double.IsFinite(pageOffset);
    }

    public static bool PageOffsetReached(
        double actual,
        double target) =>
        Math.Abs(
            ClampNormalized(actual)
            - ClampNormalized(target))
        <= PositionTolerance;
}
