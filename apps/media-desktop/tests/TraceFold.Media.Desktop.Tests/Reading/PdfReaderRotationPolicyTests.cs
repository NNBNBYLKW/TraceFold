using TraceFold.Media.Desktop.Reading;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class PdfReaderRotationPolicyTests
{
    [Theory]
    [InlineData(0, 90, 270)]
    [InlineData(90, 180, 0)]
    [InlineData(180, 270, 90)]
    [InlineData(270, 0, 180)]
    [InlineData(-90, 0, 180)]
    [InlineData(450, 180, 0)]
    public void Rotation_is_bounded_to_cardinal_angles(
        int current,
        int expectedRight,
        int expectedLeft)
    {
        Assert.Equal(
            expectedRight,
            PdfReaderRotationPolicy.RotateRight(current));
        Assert.Equal(
            expectedLeft,
            PdfReaderRotationPolicy.RotateLeft(current));
        Assert.InRange(
            PdfReaderRotationPolicy.Normalize(current),
            0,
            359);
    }

    [Theory]
    [InlineData(0, 800d, 1200d, 0d, 0d)]
    [InlineData(90, 1200d, 800d, 200d, -200d)]
    [InlineData(180, 800d, 1200d, 0d, 0d)]
    [InlineData(270, 1200d, 800d, 200d, -200d)]
    public void Geometry_swaps_non_square_layout_dimensions_and_translates_into_positive_quadrant(
        int degrees,
        double expectedWidth,
        double expectedHeight,
        double expectedTranslateX,
        double expectedTranslateY)
    {
        Assert.True(PdfReaderRotationPolicy.TryCreateGeometry(
            degrees,
            unrotatedWidth: 800d,
            unrotatedHeight: 1200d,
            out PdfReaderRotationGeometry geometry));

        Assert.Equal(degrees, geometry.Degrees);
        Assert.Equal(expectedWidth, geometry.Width, precision: 6);
        Assert.Equal(expectedHeight, geometry.Height, precision: 6);
        Assert.Equal(
            expectedTranslateX,
            geometry.TranslateX,
            precision: 6);
        Assert.Equal(
            expectedTranslateY,
            geometry.TranslateY,
            precision: 6);
    }

    [Fact]
    public void Centered_transform_maps_all_corners_and_an_inner_point_for_a_non_square_page()
    {
        const double width = 800d;
        const double height = 1200d;
        Assert.True(PdfReaderRotationPolicy.TryCreateGeometry(
            90,
            width,
            height,
            out PdfReaderRotationGeometry geometry));

        PdfReaderRotationPoint topLeft =
            PdfReaderRotationPolicy.MapPointThroughLayout(
                geometry,
                width,
                height,
                0d,
                0d);
        PdfReaderRotationPoint topRight =
            PdfReaderRotationPolicy.MapPointThroughLayout(
                geometry,
                width,
                height,
                width,
                0d);
        PdfReaderRotationPoint bottomRight =
            PdfReaderRotationPolicy.MapPointThroughLayout(
                geometry,
                width,
                height,
                width,
                height);
        PdfReaderRotationPoint bottomLeft =
            PdfReaderRotationPolicy.MapPointThroughLayout(
                geometry,
                width,
                height,
                0d,
                height);
        PdfReaderRotationPoint inner =
            PdfReaderRotationPolicy.MapPointThroughLayout(
                geometry,
                width,
                height,
                120d,
                430d);

        AssertPoint(1200d, 0d, topLeft);
        AssertPoint(1200d, 800d, topRight);
        AssertPoint(0d, 800d, bottomRight);
        AssertPoint(0d, 0d, bottomLeft);
        AssertPoint(770d, 120d, inner);
        foreach (PdfReaderRotationPoint point in new[]
                 {
                     topLeft,
                     topRight,
                     bottomRight,
                     bottomLeft,
                     inner
                 })
        {
            Assert.InRange(point.X, 0d, geometry.Width);
            Assert.InRange(point.Y, 0d, geometry.Height);
        }

        Assert.Equal(1202d, geometry.Width + 2d);
        Assert.Equal(802d, geometry.Height + 2d);

        PdfReaderRotationPoint withoutTranslation =
            PdfReaderRotationPolicy.MapPointThroughLayout(
                geometry with { TranslateX = 0d },
                width,
                height,
                120d,
                430d);
        PdfReaderRotationPoint reversedTranslation =
            PdfReaderRotationPolicy.MapPointThroughLayout(
                geometry with { TranslateY = -geometry.TranslateY },
                width,
                height,
                120d,
                430d);
        AssertPoint(570d, 120d, withoutTranslation);
        AssertPoint(770d, 520d, reversedTranslation);
    }

    [Fact]
    public void Four_quarter_turns_round_trip_and_keep_every_corner_inside()
    {
        const double width = 731d;
        const double height = 1189d;
        for (int degrees = 0; degrees < 360; degrees += 90)
        {
            Assert.True(PdfReaderRotationPolicy.TryCreateGeometry(
                degrees,
                width,
                height,
                out PdfReaderRotationGeometry geometry));
            foreach ((double x, double y) in new[]
                     {
                         (0d, 0d),
                         (width, 0d),
                         (width, height),
                         (0d, height)
                     })
            {
                PdfReaderRotationPoint mapped =
                    PdfReaderRotationPolicy.MapPointThroughLayout(
                        geometry,
                        width,
                        height,
                        x,
                        y);
                Assert.InRange(mapped.X, 0d, geometry.Width);
                Assert.InRange(mapped.Y, 0d, geometry.Height);
            }
        }

        Assert.Equal(
            0,
            PdfReaderRotationPolicy.RotateRight(
                PdfReaderRotationPolicy.RotateLeft(0)));
        Assert.Equal(
            0,
            PdfReaderRotationPolicy.RotateLeft(
                PdfReaderRotationPolicy.RotateRight(0)));
    }

    [Theory]
    [InlineData(45, 800d, 1200d)]
    [InlineData(90, 0d, 1200d)]
    [InlineData(180, double.NaN, 1200d)]
    [InlineData(270, 800d, double.PositiveInfinity)]
    public void Invalid_rotation_or_measurement_fails_closed(
        int degrees,
        double width,
        double height)
    {
        Assert.False(PdfReaderRotationPolicy.TryCreateGeometry(
            degrees,
            width,
            height,
            out _));
    }

    [Fact]
    public void Stale_rotation_callbacks_cannot_complete_a_newer_request()
    {
        var state = new PdfReaderRotationRequestState();
        long first = state.Begin();
        long second = state.Begin();

        Assert.False(state.IsCurrent(first));
        Assert.False(state.TryComplete(first));
        Assert.True(state.IsCurrent(second));
        Assert.True(state.TryComplete(second));
        Assert.False(state.IsCurrent(second));

        long afterCompletion = state.Begin();
        state.Cancel();
        Assert.False(state.IsCurrent(afterCompletion));
        Assert.False(state.TryComplete(afterCompletion));
    }

    [Theory]
    [InlineData(1d, 0d, 0d, PdfReaderRotationViewStatus.AtTarget)]
    [InlineData(1.01d, -1d, 1d, PdfReaderRotationViewStatus.AtTarget)]
    [InlineData(1.02d, 0d, 0d, PdfReaderRotationViewStatus.NotAtTarget)]
    [InlineData(1d, 1.02d, 0d, PdfReaderRotationViewStatus.NotAtTarget)]
    [InlineData(double.NaN, 0d, 0d, PdfReaderRotationViewStatus.Invalid)]
    [InlineData(1d, double.PositiveInfinity, 0d, PdfReaderRotationViewStatus.Invalid)]
    public void View_completion_requires_finite_target_zoom_and_origin_offsets(
        double zoom,
        double horizontalOffset,
        double verticalOffset,
        PdfReaderRotationViewStatus expected)
    {
        Assert.Equal(
            expected,
            PdfReaderRotationPolicy.ObserveView(
                zoom,
                horizontalOffset,
                verticalOffset,
                targetZoom: 1d));
    }

    [Theory]
    [InlineData(
        false,
        PdfReaderRotationViewStatus.AtTarget,
        PdfReaderRotationCompletionAction.Complete)]
    [InlineData(
        false,
        PdfReaderRotationViewStatus.NotAtTarget,
        PdfReaderRotationCompletionAction.Fail)]
    [InlineData(
        true,
        PdfReaderRotationViewStatus.NotAtTarget,
        PdfReaderRotationCompletionAction.Wait)]
    [InlineData(
        true,
        PdfReaderRotationViewStatus.Invalid,
        PdfReaderRotationCompletionAction.Wait)]
    public void Change_return_requires_a_fresh_view_observation(
        bool changeAccepted,
        PdfReaderRotationViewStatus observation,
        PdfReaderRotationCompletionAction expected)
    {
        Assert.Equal(
            expected,
            PdfReaderRotationPolicy.DecideAfterViewChange(
                changeAccepted,
                observation));
    }

    [Theory]
    [InlineData(
        PdfReaderRotationViewStatus.AtTarget,
        1,
        PdfReaderRotationCompletionAction.Complete)]
    [InlineData(
        PdfReaderRotationViewStatus.NotAtTarget,
        0,
        PdfReaderRotationCompletionAction.Retry)]
    [InlineData(
        PdfReaderRotationViewStatus.NotAtTarget,
        1,
        PdfReaderRotationCompletionAction.Fail)]
    [InlineData(
        PdfReaderRotationViewStatus.Invalid,
        0,
        PdfReaderRotationCompletionAction.Retry)]
    public void Settled_view_bounds_the_single_retry(
        PdfReaderRotationViewStatus observation,
        int retryCount,
        PdfReaderRotationCompletionAction expected)
    {
        Assert.Equal(
            expected,
            PdfReaderRotationPolicy.DecideAfterSettledView(
                observation,
                retryCount,
                maximumViewRequests:
                    MaximumEBookPdfRotationSettlementPasses));
    }

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(0, 0)]
    public void Invalid_change_retry_bounds_fail_closed(
        int retryCount,
        int maximumViewRequests)
    {
        Assert.Equal(
            PdfReaderRotationCompletionAction.Fail,
            PdfReaderRotationPolicy.DecideAfterSettledView(
                PdfReaderRotationViewStatus.NotAtTarget,
                retryCount,
                maximumViewRequests));
    }

    [Theory]
    [InlineData(false, false, true, true, true, false)]
    [InlineData(true, true, false, true, true, false)]
    [InlineData(true, false, false, true, true, false)]
    [InlineData(true, false, true, false, true, false)]
    [InlineData(true, false, true, true, false, false)]
    [InlineData(true, false, true, true, true, true)]
    public void Rotation_layout_waits_for_the_first_visible_current_frame(
        bool isLoaded,
        bool isLoading,
        bool pageVisible,
        bool viewerVisible,
        bool identityCurrent,
        bool expected)
    {
        Assert.Equal(
            expected,
            PdfReaderRotationLayoutPolicy.CanMeasure(
                isLoaded,
                isLoading,
                pageVisible,
                viewerVisible,
                identityCurrent));
    }

    [Fact]
    public void Rotation_layout_recovery_is_generation_guarded_and_bounded()
    {
        var recovery = new PdfReaderRotationLayoutRecoveryState();
        long first = recovery.Begin();
        long second = recovery.Begin();
        Assert.False(recovery.IsCurrent(0));
        Assert.False(recovery.IsCurrent(first));
        Assert.True(recovery.IsCurrent(second));
        recovery.Cancel();
        Assert.False(recovery.IsCurrent(second));

        for (int failedPasses = 0;
             failedPasses < PdfReaderRotationLayoutPolicy.MaximumRecoveryPasses - 1;
             failedPasses++)
        {
            Assert.True(PdfReaderRotationLayoutPolicy.CanRetry(failedPasses));
        }
        Assert.False(PdfReaderRotationLayoutPolicy.CanRetry(-1));
        Assert.False(PdfReaderRotationLayoutPolicy.CanRetry(
            PdfReaderRotationLayoutPolicy.MaximumRecoveryPasses - 1));
    }

    private static void AssertPoint(
        double expectedX,
        double expectedY,
        PdfReaderRotationPoint actual)
    {
        Assert.Equal(expectedX, actual.X, precision: 6);
        Assert.Equal(expectedY, actual.Y, precision: 6);
    }

    private const int MaximumEBookPdfRotationSettlementPasses = 2;
}
