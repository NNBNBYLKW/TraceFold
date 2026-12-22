namespace TraceFold.Media.Desktop.Controls;

internal readonly record struct ComicPageFitWidthPageSize(
    double Width,
    double Height);

internal readonly record struct ComicPageFitWidthLayoutResult(
    double FrameWidth,
    double FrameHeight,
    ComicPageFitWidthPageSize Primary,
    ComicPageFitWidthPageSize? Companion)
{
    public bool HasCompanion => Companion is not null;
}

internal static class ComicPageFitWidthLayout
{
    public const double PairGap = 4d;

    public static bool TryCalculate(
        double viewportWidth,
        double borderWidth,
        double primaryPixelWidth,
        double primaryPixelHeight,
        double companionPixelWidth,
        double companionPixelHeight,
        bool includeCompanion,
        out ComicPageFitWidthLayoutResult layout)
    {
        layout = default;
        if (!IsPositiveFinite(viewportWidth)
            || !double.IsFinite(borderWidth)
            || borderWidth < 0
            || !IsPositiveFinite(primaryPixelWidth)
            || !IsPositiveFinite(primaryPixelHeight))
        {
            return false;
        }

        double contentWidth = Math.Max(1d, viewportWidth - borderWidth);
        bool hasCompanion = includeCompanion
            && IsPositiveFinite(companionPixelWidth)
            && IsPositiveFinite(companionPixelHeight);
        if (hasCompanion)
        {
            double columnWidth = Math.Max(
                1d,
                (contentWidth - PairGap) / 2d);
            double primaryHeight = Math.Max(
                1d,
                primaryPixelHeight * columnWidth / primaryPixelWidth);
            double companionHeight = Math.Max(
                1d,
                companionPixelHeight * columnWidth / companionPixelWidth);
            double frameHeight = Math.Max(
                primaryHeight,
                companionHeight) + borderWidth;
            double frameWidth =
                columnWidth + columnWidth + PairGap + borderWidth;
            if (!IsPositiveFinite(primaryHeight)
                || !IsPositiveFinite(companionHeight)
                || !IsPositiveFinite(frameHeight)
                || !IsPositiveFinite(frameWidth))
            {
                return false;
            }

            layout = new ComicPageFitWidthLayoutResult(
                frameWidth,
                frameHeight,
                new ComicPageFitWidthPageSize(
                    columnWidth,
                    primaryHeight),
                new ComicPageFitWidthPageSize(
                    columnWidth,
                    companionHeight));
            return true;
        }

        double height = Math.Max(
            1d,
            primaryPixelHeight * contentWidth / primaryPixelWidth);
        double singleFrameWidth = contentWidth + borderWidth;
        double singleFrameHeight = height + borderWidth;
        if (!IsPositiveFinite(height)
            || !IsPositiveFinite(singleFrameWidth)
            || !IsPositiveFinite(singleFrameHeight))
        {
            return false;
        }

        layout = new ComicPageFitWidthLayoutResult(
            singleFrameWidth,
            singleFrameHeight,
            new ComicPageFitWidthPageSize(contentWidth, height),
            null);
        return true;
    }

    private static bool IsPositiveFinite(double value) =>
        double.IsFinite(value) && value > 0;
}
