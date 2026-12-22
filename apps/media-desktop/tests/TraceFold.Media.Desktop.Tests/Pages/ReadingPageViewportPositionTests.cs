using TraceFold.Media.Desktop.Pages;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class ReadingPageViewportPositionTests
{
    [Theory]
    [InlineData(0, 500, 0)]
    [InlineData(250, 500, 0.5)]
    [InlineData(500, 500, 1)]
    [InlineData(800, 500, 1)]
    [InlineData(-10, 500, 0)]
    public void Normalize_maps_scroll_range_to_a_clamped_fraction(
        double verticalOffset,
        double scrollableHeight,
        double expected)
    {
        Assert.Equal(
            expected,
            ReadingPageViewportPosition.Normalize(
                verticalOffset,
                scrollableHeight));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, -1)]
    [InlineData(10, double.NaN)]
    [InlineData(10, double.PositiveInfinity)]
    [InlineData(double.NaN, 10)]
    [InlineData(double.NegativeInfinity, 10)]
    public void Normalize_returns_top_for_an_unusable_range(
        double verticalOffset,
        double scrollableHeight)
    {
        Assert.Equal(
            0,
            ReadingPageViewportPosition.Normalize(
                verticalOffset,
                scrollableHeight));
    }

    [Theory]
    [InlineData(0, 500, 0)]
    [InlineData(0.5, 500, 250)]
    [InlineData(1, 500, 500)]
    [InlineData(-1, 500, 0)]
    [InlineData(2, 500, 500)]
    public void ToVerticalOffset_maps_a_clamped_fraction(
        double pageOffset,
        double scrollableHeight,
        double expected)
    {
        Assert.Equal(
            expected,
            ReadingPageViewportPosition.ToVerticalOffset(
                pageOffset,
                scrollableHeight));
    }

    [Theory]
    [InlineData(0.5, 0)]
    [InlineData(0.5, -1)]
    [InlineData(0.5, double.NaN)]
    [InlineData(double.NaN, 500)]
    [InlineData(double.PositiveInfinity, 500)]
    public void ToVerticalOffset_returns_top_for_an_unusable_value(
        double pageOffset,
        double scrollableHeight)
    {
        Assert.Equal(
            0,
            ReadingPageViewportPosition.ToVerticalOffset(
                pageOffset,
                scrollableHeight));
    }

    [Fact]
    public void Queued_zoom_is_discarded_after_restore_intent_changes()
    {
        var queued = new ReadingViewportZoomApplyTicket(
            PresentationGeneration: 12,
            ApplyRequestVersion: 8,
            IntentVersion: 3);

        Assert.True(queued.IsCurrent(
            presentationGeneration: 12,
            applyRequestVersion: 8,
            intentVersion: 3));
        Assert.False(queued.IsCurrent(
            presentationGeneration: 13,
            applyRequestVersion: 8,
            intentVersion: 3));
        Assert.False(queued.IsCurrent(
            presentationGeneration: 12,
            applyRequestVersion: 9,
            intentVersion: 3));
        Assert.False(queued.IsCurrent(
            presentationGeneration: 12,
            applyRequestVersion: 8,
            intentVersion: 4));
    }

    [Theory]
    [InlineData(0.6, 0, false, true)]
    [InlineData(0.6, 500, false, false)]
    [InlineData(0.6, 0, true, false)]
    [InlineData(0, 0, false, false)]
    public void Fit_width_is_only_a_fallback_when_no_scroll_range_exists(
        double pageOffset,
        double scrollableHeight,
        bool fitWidthSinglePage,
        bool expected)
    {
        Assert.Equal(
            expected,
            ReadingPageViewportPosition.ShouldEnableFitWidthForRestore(
                pageOffset,
                scrollableHeight,
                fitWidthSinglePage));
    }

    [Theory]
    [InlineData(100, 300, 100, 100, 1000, 200, 100, 340, 100, 20)]
    [InlineData(100, 300, 200, 100, 100, 200, 175, 300, 50, 100)]
    [InlineData(100, 300, 300, 260, 100, 100, 120, 300, 260, 260)]
    public void Uniform_image_bounds_exclude_parent_letterboxing(
        double elementLeft,
        double elementTop,
        double elementWidth,
        double elementHeight,
        double pixelWidth,
        double pixelHeight,
        double expectedLeft,
        double expectedTop,
        double expectedWidth,
        double expectedHeight)
    {
        Assert.True(
            ReadingPageViewportPosition.TryGetUniformContentBounds(
                elementLeft,
                elementTop,
                elementWidth,
                elementHeight,
                pixelWidth,
                pixelHeight,
                out double left,
                out double top,
                out double width,
                out double height));

        Assert.Equal(expectedLeft, left, precision: 6);
        Assert.Equal(expectedTop, top, precision: 6);
        Assert.Equal(expectedWidth, width, precision: 6);
        Assert.Equal(expectedHeight, height, precision: 6);
    }

    [Fact]
    public void Continuous_target_uses_only_the_page_image_scroll_range()
    {
        Assert.True(
            ReadingPageViewportPosition.TryResolveContinuousPageTarget(
                contentTopInViewport: 120,
                contentHeight: 800,
                viewportHeight: 400,
                currentVerticalOffset: 50,
                documentScrollableHeight: 5000,
                pageOffset: 0.5,
                out double targetVerticalOffset,
                out double localScrollableHeight));

        Assert.Equal(400, localScrollableHeight);
        Assert.Equal(370, targetVerticalOffset);
    }

    [Fact]
    public void Continuous_target_cannot_claim_a_nonzero_offset_for_a_short_image()
    {
        Assert.False(
            ReadingPageViewportPosition.TryResolveContinuousPageTarget(
                contentTopInViewport: 80,
                contentHeight: 300,
                viewportHeight: 400,
                currentVerticalOffset: 20,
                documentScrollableHeight: 2000,
                pageOffset: 0.6,
                out _,
                out double localScrollableHeight));

        Assert.Equal(0, localScrollableHeight);
    }

    [Fact]
    public void Continuous_target_clamping_is_detectable_as_a_missed_offset()
    {
        Assert.True(
            ReadingPageViewportPosition.TryResolveContinuousPageTarget(
                contentTopInViewport: 120,
                contentHeight: 800,
                viewportHeight: 400,
                currentVerticalOffset: 50,
                documentScrollableHeight: 300,
                pageOffset: 0.5,
                out double targetVerticalOffset,
                out _));

        Assert.Equal(300, targetVerticalOffset);
        double resultingContentTop =
            120 - (targetVerticalOffset - 50);
        double actual =
            ReadingPageViewportPosition.NormalizeContinuousPageOffset(
                resultingContentTop,
                contentHeight: 800,
                viewportHeight: 400);
        Assert.Equal(0.325, actual, precision: 6);
        Assert.False(
            ReadingPageViewportPosition.PageOffsetReached(
                actual,
                target: 0.5));
    }

    [Fact]
    public void Continuous_saved_offset_requires_positive_real_image_intersection()
    {
        Assert.True(
            ReadingPageViewportPosition
                .TryNormalizeContinuousVisiblePageOffset(
                    contentLeft: 0,
                    contentTop: -900,
                    contentWidth: 1000,
                    contentHeight: 2400,
                    viewportWidth: 1000,
                    viewportHeight: 600,
                    out double middle));
        Assert.Equal(0.5, middle, precision: 6);

        Assert.False(
            ReadingPageViewportPosition
                .TryNormalizeContinuousVisiblePageOffset(
                    contentLeft: 0,
                    contentTop: 1800,
                    contentWidth: 1000,
                    contentHeight: 2000,
                    viewportWidth: 1000,
                    viewportHeight: 800,
                    out _));
        Assert.False(
            ReadingPageViewportPosition
                .TryNormalizeContinuousVisiblePageOffset(
                    contentLeft: 1200,
                    contentTop: 100,
                    contentWidth: 800,
                    contentHeight: 1600,
                    viewportWidth: 1000,
                    viewportHeight: 800,
                    out _));
        Assert.False(
            ReadingPageViewportPosition
                .TryNormalizeContinuousVisiblePageOffset(
                    contentLeft: 0,
                    contentTop: 0,
                    contentWidth: 1000,
                    contentHeight: 0,
                    viewportWidth: 1000,
                    viewportHeight: 800,
                    out _));
        Assert.False(
            ReadingPageViewportPosition
                .TryNormalizeContinuousVisiblePageOffset(
                    contentLeft: 0,
                    contentTop: double.NaN,
                    contentWidth: 1000,
                    contentHeight: 2000,
                    viewportWidth: 1000,
                    viewportHeight: 800,
                    out _));
    }

    [Fact]
    public void Continuous_saved_target_uses_absolute_document_geometry()
    {
        Assert.True(
            ReadingPageViewportPosition.TryResolveContinuousPageTarget(
                contentTopInViewport: 0,
                contentHeight: 2000,
                viewportHeight: 800,
                currentVerticalOffset: 1800,
                documentScrollableHeight: 5000,
                pageOffset: 0.5,
                out double targetVerticalOffset,
                out double localScrollableHeight));

        Assert.Equal(1200, localScrollableHeight);
        Assert.Equal(2400, targetVerticalOffset);
    }
}
