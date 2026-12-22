using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Reading;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class PdfReaderZoomPolicyTests
{
    [Theory]
    [InlineData(1f, 1.25f)]
    [InlineData(1.5f, 2f)]
    [InlineData(3f, 3f)]
    public void Keyboard_increases_use_the_next_bounded_stop(
        float current,
        float expected)
    {
        Assert.Equal(
            expected,
            PdfReaderZoomPolicy.NextHigher(current));
    }

    [Theory]
    [InlineData(1f, 0.75f)]
    [InlineData(1.5f, 1.25f)]
    [InlineData(0.5f, 0.5f)]
    public void Keyboard_decreases_use_the_previous_bounded_stop(
        float current,
        float expected)
    {
        Assert.Equal(
            expected,
            PdfReaderZoomPolicy.NextLower(current));
    }

    [Theory]
    [InlineData(float.NaN, 1f)]
    [InlineData(float.PositiveInfinity, 1f)]
    [InlineData(0.1f, 0.5f)]
    [InlineData(4f, 3f)]
    public void Unsupported_values_are_kept_in_the_viewport_budget(
        float value,
        float expected)
    {
        Assert.Equal(expected, PdfReaderZoomPolicy.Clamp(value));
    }

    [Theory]
    [InlineData(1f, 100)]
    [InlineData(1.5f, 150)]
    [InlineData(2f, 200)]
    public void Percentage_reports_the_actual_requested_zoom(
        float zoom,
        int expected)
    {
        Assert.Equal(expected, PdfReaderZoomPolicy.Percentage(zoom));
    }

    [Theory]
    [InlineData(400d, 1000d, 0.5f, true)]
    [InlineData(800d, 1000d, 0.8f, false)]
    [InlineData(1200d, 1000d, 1.2f, false)]
    [InlineData(4000d, 1000d, 3f, true)]
    public void Fit_width_uses_unscaled_page_layout_width_and_bounds(
        double viewportWidth,
        double pageWidth,
        float expectedZoom,
        bool expectedBoundary)
    {
        Assert.True(PdfReaderZoomPolicy.TryFitWidth(
            viewportWidth,
            pageWidth,
            out float zoom,
            out bool boundaryReached));
        Assert.Equal(expectedZoom, zoom, precision: 6);
        Assert.Equal(expectedBoundary, boundaryReached);
    }

    [Theory]
    [InlineData(0d, 1000d)]
    [InlineData(double.NaN, 1000d)]
    [InlineData(800d, 0d)]
    [InlineData(800d, double.PositiveInfinity)]
    public void Fit_width_fails_closed_when_layout_is_not_measurable(
        double viewportWidth,
        double pageWidth)
    {
        Assert.False(PdfReaderZoomPolicy.TryFitWidth(
            viewportWidth,
            pageWidth,
            out _,
            out _));
    }

    [Theory]
    [InlineData(800d, 1000d, 0.8f, true)]
    [InlineData(800d, 1000d, 0.81f, false)]
    [InlineData(0d, 1000d, 1f, false)]
    public void Fit_width_result_requires_the_actual_scaled_width(
        double viewportWidth,
        double pageWidth,
        float zoom,
        bool expected)
    {
        Assert.Equal(
            expected,
            PdfReaderZoomPolicy.DoesScaleFitWidth(
                viewportWidth,
                pageWidth,
                zoom));
    }

    [Theory]
    [InlineData(600d, 800d, 1000d, 1500d, 0.533333f, false)]
    [InlineData(800d, 500d, 1200d, 600d, 0.666667f, false)]
    [InlineData(300d, 300d, 1000d, 1000d, 0.5f, true)]
    [InlineData(4000d, 4000d, 1000d, 1000d, 3f, true)]
    public void Fit_page_uses_both_unscaled_layout_dimensions_and_bounds(
        double viewportWidth,
        double viewportHeight,
        double pageWidth,
        double pageHeight,
        float expectedZoom,
        bool expectedBoundary)
    {
        Assert.True(PdfReaderZoomPolicy.TryFitPage(
            viewportWidth,
            viewportHeight,
            pageWidth,
            pageHeight,
            out float zoom,
            out bool boundaryReached));
        Assert.Equal(expectedZoom, zoom, precision: 5);
        Assert.Equal(expectedBoundary, boundaryReached);
    }

    [Fact]
    public void Fit_page_detects_the_minimum_boundary_before_geometry_tolerance()
    {
        Assert.True(PdfReaderZoomPolicy.TryFitPage(
            1000d,
            798.5d,
            1000d,
            1600d,
            out float zoom,
            out bool boundaryReached));

        Assert.Equal(0.5f, zoom, precision: 6);
        Assert.True(boundaryReached);
        Assert.False(PdfReaderZoomPolicy.DoesScaleFitPage(
            1000d,
            798.5d,
            1000d,
            1600d,
            zoom));
        Assert.True(PdfReaderZoomPolicy.ShouldReportFitPageLimited(
            zoom,
            boundaryReached,
            pageSizeFits: false));
    }

    [Theory]
    [InlineData(0d, 800d, 1000d, 1500d)]
    [InlineData(600d, 0d, 1000d, 1500d)]
    [InlineData(600d, 800d, 0d, 1500d)]
    [InlineData(600d, 800d, 1000d, double.NaN)]
    public void Fit_page_fails_closed_when_layout_is_not_measurable(
        double viewportWidth,
        double viewportHeight,
        double pageWidth,
        double pageHeight)
    {
        Assert.False(PdfReaderZoomPolicy.TryFitPage(
            viewportWidth,
            viewportHeight,
            pageWidth,
            pageHeight,
            out _,
            out _));
    }

    [Theory]
    [InlineData(600d, 800d, 1000d, 1500d, 0.533333f, true)]
    [InlineData(600d, 800d, 1000d, 1500d, 0.54f, false)]
    [InlineData(300d, 300d, 1000d, 1000d, 0.5f, false)]
    [InlineData(4000d, 4000d, 1000d, 1000d, 3f, true)]
    public void Fit_page_result_requires_both_actual_scaled_dimensions(
        double viewportWidth,
        double viewportHeight,
        double pageWidth,
        double pageHeight,
        float zoom,
        bool expected)
    {
        Assert.Equal(
            expected,
            PdfReaderZoomPolicy.DoesScaleFitPage(
                viewportWidth,
                viewportHeight,
                pageWidth,
                pageHeight,
                zoom));
    }

    [Theory]
    [InlineData(0d, 0d, 600d, 800d, true)]
    [InlineData(-0.5d, -0.5d, 600d, 800d, true)]
    [InlineData(-17d, 0d, 600d, 800d, false)]
    [InlineData(0d, 4d, 600d, 800d, false)]
    [InlineData(0d, 0d, 601.5d, 800d, false)]
    public void Fit_page_requires_all_transformed_page_edges_to_remain_visible(
        double left,
        double top,
        double width,
        double height,
        bool expected)
    {
        Assert.Equal(
            expected,
            PdfReaderZoomPolicy.DoesPageBoundsFitViewport(
                left,
                top,
                width,
                height,
                600d,
                800d));
    }

    [Fact]
    public void Fit_page_origin_does_not_hide_a_transformed_edge_failure()
    {
        const double horizontalOffset = 0d;
        const double verticalOffset = 0d;

        Assert.True(
            horizontalOffset
                <= PdfReaderZoomPolicy.FitPageToleranceDip
            && verticalOffset
                <= PdfReaderZoomPolicy.FitPageToleranceDip);
        Assert.False(PdfReaderZoomPolicy.DoesPageBoundsFitViewport(
            left: -17d,
            top: 0d,
            width: 600d,
            height: 800d,
            viewportWidth: 600d,
            viewportHeight: 800d));
    }

    [Theory]
    [InlineData(3f, true, true, false)]
    [InlineData(3f, true, false, false)]
    [InlineData(0.5f, true, false, true)]
    [InlineData(0.5f, false, false, false)]
    public void Fit_page_limit_text_is_reserved_for_a_real_minimum_size_failure(
        float zoom,
        bool boundaryReached,
        bool pageSizeFits,
        bool expected)
    {
        Assert.Equal(
            expected,
            PdfReaderZoomPolicy.ShouldReportFitPageLimited(
                zoom,
                boundaryReached,
                pageSizeFits));
    }

    [Fact]
    public void A_new_book_or_reopen_resets_but_page_turns_do_not()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        var state = new PdfReaderZoomSessionState();

        Assert.True(state.Observe(first, true, EBookFormat.Pdf));
        Assert.False(state.Observe(first, true, EBookFormat.Pdf));
        Assert.True(state.Observe(second, true, EBookFormat.Pdf));
        Assert.False(state.Observe(null, false, EBookFormat.Pdf));
        Assert.True(state.Observe(second, true, EBookFormat.Pdf));
        Assert.False(state.Observe(second, true, EBookFormat.Epub));
        Assert.True(state.Observe(second, true, EBookFormat.Pdf));
    }

    [Fact]
    public void Page_turn_restores_the_last_stable_zoom_and_reasserts_a_late_reset()
    {
        Guid assetId = Guid.NewGuid();
        object firstImage = new();
        object secondImage = new();
        var state = new EBookPdfZoomRetentionState();
        var firstPresentation =
            new EBookPdfZoomPresentationIdentity(
                assetId,
                SessionGeneration: 7,
                PageIndex: 0,
                firstImage,
                PageVisible: true,
                ViewerVisible: true);

        _ = state.ObservePresentation(firstPresentation);
        _ = state.AcceptUserZoom(1.5f);
        var hiddenPresentation =
            firstPresentation with
            {
                Image = null,
                PageVisible = false,
                ViewerVisible = false
            };
        _ = state.ObservePresentation(hiddenPresentation);
        var secondPresentation =
            firstPresentation with
            {
                PageIndex = 1,
                Image = secondImage
            };
        var secondTicket =
            state.ObservePresentation(secondPresentation);

        Assert.True(state.TryBeginRestore(
            secondTicket,
            secondPresentation,
            out float restoredZoom));
        Assert.Equal(1.5f, restoredZoom);
        Assert.True(state.TryGetRestoreMismatch(
            actualZoom: 1f,
            out float reassertedZoom));
        Assert.Equal(1.5f, reassertedZoom);
        Assert.True(state.TryPrepareRestoreRetry(
            actualZoom: 1f,
            maximumAttempts: 2,
            out reassertedZoom));
        Assert.Equal(1.5f, reassertedZoom);
        Assert.Equal(1.5f, state.StableZoom);
        Assert.True(state.ObserveFinalVisibleZoom(1.5f));
        Assert.Equal(1.5f, state.StableZoom);
    }

    [Fact]
    public void Repeatedly_clamped_restore_stops_and_records_the_actual_zoom()
    {
        Guid assetId = Guid.NewGuid();
        object image = new();
        var state = new EBookPdfZoomRetentionState();
        var visibleIdentity =
            new EBookPdfZoomPresentationIdentity(
                assetId,
                SessionGeneration: 11,
                PageIndex: 1,
                image,
                PageVisible: true,
                ViewerVisible: true);
        _ = state.ObservePresentation(visibleIdentity);
        _ = state.AcceptUserZoom(1.5f);
        _ = state.ObservePresentation(
            visibleIdentity with
            {
                Image = null,
                PageVisible = false,
                ViewerVisible = false
            });
        var ticket =
            state.ObservePresentation(visibleIdentity);
        Assert.True(state.TryBeginRestore(
            ticket,
            visibleIdentity,
            out _));

        Assert.True(state.TryPrepareRestoreRetry(
            actualZoom: 1f,
            maximumAttempts: 2,
            out float retryZoom));
        Assert.Equal(1.5f, retryZoom);
        Assert.False(state.TryPrepareRestoreRetry(
            actualZoom: 1f,
            maximumAttempts: 2,
            out _));
        Assert.Equal(1f, state.StableZoom);
        Assert.False(state.TryGetRestoreMismatch(
            actualZoom: 1f,
            out _));
        Assert.True(state.ObserveFinalVisibleZoom(1f));
        Assert.Equal(1f, state.StableZoom);
    }

    [Fact]
    public void A_restored_zoom_has_one_bounded_reassertion_before_it_settles_on_actual()
    {
        Guid assetId = Guid.NewGuid();
        object image = new();
        var state = new EBookPdfZoomRetentionState();
        var visibleIdentity =
            new EBookPdfZoomPresentationIdentity(
                assetId,
                SessionGeneration: 13,
                PageIndex: 1,
                image,
                PageVisible: true,
                ViewerVisible: true);
        _ = state.ObservePresentation(visibleIdentity);
        _ = state.AcceptUserZoom(1.5f);
        _ = state.ObservePresentation(
            visibleIdentity with
            {
                Image = null,
                PageVisible = false,
                ViewerVisible = false
            });
        var ticket =
            state.ObservePresentation(visibleIdentity);
        Assert.True(state.TryBeginRestore(
            ticket,
            visibleIdentity,
            out _));

        Assert.True(state.TryPrepareRestoreRetry(
            actualZoom: 1f,
            maximumAttempts: 2,
            out _));
        Assert.True(state.ObserveFinalVisibleZoom(1.5f));
        Assert.False(state.TryPrepareRestoreRetry(
            actualZoom: 1f,
            maximumAttempts: 2,
            out _));
        Assert.Equal(1f, state.StableZoom);
        Assert.True(state.ObserveFinalVisibleZoom(1f));
    }

    [Fact]
    public void Stale_presentations_and_user_zoom_intents_cannot_restore_old_zoom()
    {
        Guid assetId = Guid.NewGuid();
        object oldImage = new();
        object currentImage = new();
        var state = new EBookPdfZoomRetentionState();
        var oldIdentity =
            new EBookPdfZoomPresentationIdentity(
                assetId,
                SessionGeneration: 3,
                PageIndex: 0,
                oldImage,
                PageVisible: true,
                ViewerVisible: true);

        var oldTicket =
            state.ObservePresentation(oldIdentity);
        var currentIdentity =
            oldIdentity with
            {
                PageIndex = 1,
                Image = currentImage
            };
        var currentTicket =
            state.ObservePresentation(currentIdentity);

        Assert.False(state.IsPresentationCurrent(
            oldTicket,
            currentIdentity));
        Assert.False(state.TryBeginRestore(
            oldTicket,
            currentIdentity,
            out _));
        Assert.True(state.TryBeginRestore(
            currentTicket,
            currentIdentity,
            out _));

        long userIntent =
            state.AcceptUserZoom(2f);
        Assert.Equal(userIntent, currentTicket.IntentGeneration + 1);
        Assert.False(state.IsPresentationCurrent(
            currentTicket,
            currentIdentity));
        Assert.False(state.TryGetRestoreMismatch(
            actualZoom: 1f,
            out _));
        Assert.False(state.ObserveFinalVisibleZoom(1.5f));
        Assert.Equal(2f, state.StableZoom);
        Assert.True(state.ObserveFinalVisibleZoom(2f));
        Assert.Equal(2f, state.StableZoom);
    }

    [Fact]
    public void A_new_reader_session_resets_following_pages_to_default()
    {
        var state = new EBookPdfZoomRetentionState();
        _ = state.AcceptUserZoom(2f);
        Assert.Equal(2f, state.StableZoom);

        state.Reset();

        Assert.Equal(
            PdfReaderZoomPolicy.DefaultZoom,
            state.StableZoom);
        var identity =
            new EBookPdfZoomPresentationIdentity(
                Guid.NewGuid(),
                SessionGeneration: 1,
                PageIndex: 0,
                new object(),
                PageVisible: true,
                ViewerVisible: true);
        var ticket = state.ObservePresentation(identity);
        Assert.True(state.TryBeginRestore(
            ticket,
            identity,
            out float zoom));
        Assert.Equal(
            PdfReaderZoomPolicy.DefaultZoom,
            zoom);
    }

    [Fact]
    public void Explicit_fit_success_replaces_mode_and_rotation_uses_new_geometry()
    {
        const double viewportWidth = 720;
        const double viewportHeight = 540;
        const double landscapeWidth = 720;
        const double landscapeHeight = 480;
        Guid assetId = Guid.NewGuid();
        object image = new();
        var identity = new EBookPdfZoomPresentationIdentity(
            assetId,
            SessionGeneration: 5,
            PageIndex: 0,
            image,
            PageVisible: true,
            ViewerVisible: true);
        var state = new EBookPdfFitCarryState();
        state.ObservePresentation(identity);

        Assert.True(PdfReaderZoomPolicy.TryFitWidth(
            viewportWidth,
            landscapeWidth,
            out float widthZoom,
            out bool widthBoundary));
        Assert.Equal(1f, widthZoom);
        Assert.False(widthBoundary);
        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Width,
            identity,
            fits: true));
        Assert.Equal(
            EBookPdfFitMode.Width,
            state.CurrentMode);

        Assert.True(PdfReaderZoomPolicy.TryFitPage(
            viewportWidth,
            viewportHeight,
            landscapeWidth,
            landscapeHeight,
            out float pageZoom,
            out bool pageBoundary));
        Assert.Equal(1f, pageZoom);
        Assert.False(pageBoundary);
        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Page,
            identity,
            fits: true));
        EBookPdfFitCarryTicket carry =
            Assert.IsType<EBookPdfFitCarryTicket>(
                state.CaptureCurrent(identity));
        Assert.Equal(EBookPdfFitMode.Page, carry.Mode);

        Assert.True(PdfReaderRotationPolicy.TryCreateGeometry(
            90,
            landscapeWidth,
            landscapeHeight,
            out PdfReaderRotationGeometry rotated));
        Assert.Equal(480, rotated.Width);
        Assert.Equal(720, rotated.Height);
        Assert.True(PdfReaderZoomPolicy.TryFitWidth(
            viewportWidth,
            rotated.Width,
            out widthZoom,
            out _));
        Assert.True(PdfReaderZoomPolicy.TryFitPage(
            viewportWidth,
            viewportHeight,
            rotated.Width,
            rotated.Height,
            out pageZoom,
            out _));
        Assert.Equal(1.5f, widthZoom);
        Assert.Equal(0.75f, pageZoom);
        Assert.True(state.IsCurrent(carry, identity));
        Assert.True(state.ConfirmCarry(carry, identity));

        Assert.True(PdfReaderRotationPolicy.TryCreateGeometry(
            180,
            landscapeWidth,
            landscapeHeight,
            out PdfReaderRotationGeometry halfTurn));
        Assert.Equal(720, halfTurn.Width);
        Assert.Equal(480, halfTurn.Height);
        Assert.True(PdfReaderZoomPolicy.TryFitWidth(
            viewportWidth,
            halfTurn.Width,
            out widthZoom,
            out _));
        Assert.True(PdfReaderZoomPolicy.TryFitPage(
            viewportWidth,
            viewportHeight,
            halfTurn.Width,
            halfTurn.Height,
            out pageZoom,
            out _));
        Assert.Equal(1f, widthZoom);
        Assert.Equal(1f, pageZoom);
        Assert.True(PdfReaderZoomPolicy.IsObservedZoomAtTarget(
            observedZoom: 1d,
            targetZoom: pageZoom));

        Assert.True(PdfReaderRotationPolicy.TryCreateGeometry(
            270,
            landscapeWidth,
            landscapeHeight,
            out PdfReaderRotationGeometry threeQuarterTurn));
        Assert.True(PdfReaderZoomPolicy.TryFitWidth(
            viewportWidth,
            threeQuarterTurn.Width,
            out widthZoom,
            out _));
        Assert.True(PdfReaderZoomPolicy.TryFitPage(
            viewportWidth,
            viewportHeight,
            threeQuarterTurn.Width,
            threeQuarterTurn.Height,
            out pageZoom,
            out _));
        Assert.Equal(1.5f, widthZoom);
        Assert.Equal(0.75f, pageZoom);
    }

    [Fact]
    public void Failed_fit_does_not_replace_last_success_and_manual_zoom_cancels_it()
    {
        Guid assetId = Guid.NewGuid();
        var identity = new EBookPdfZoomPresentationIdentity(
            assetId,
            SessionGeneration: 9,
            PageIndex: 2,
            new object(),
            PageVisible: true,
            ViewerVisible: true);
        var state = new EBookPdfFitCarryState();
        state.ObservePresentation(identity);
        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Width,
            identity,
            fits: true));
        EBookPdfFitCarryTicket ticket =
            state.CaptureCurrent(identity)!.Value;

        Assert.False(state.RecordSuccessfulFit(
            EBookPdfFitMode.Page,
            identity,
            fits: false));

        Assert.Equal(EBookPdfFitMode.Width, state.CurrentMode);
        Assert.True(state.IsCurrent(ticket, identity));
        state.CancelForManualZoom();
        Assert.Null(state.CurrentMode);
        Assert.Null(state.CaptureCurrent(identity));
        Assert.False(state.IsCurrent(ticket, identity));
    }

    [Fact]
    public void Fit_carry_survives_layout_but_new_page_image_hidden_view_or_reset_clears_it()
    {
        Guid assetId = Guid.NewGuid();
        object firstImage = new();
        var identity = new EBookPdfZoomPresentationIdentity(
            assetId,
            SessionGeneration: 4,
            PageIndex: 1,
            firstImage,
            PageVisible: true,
            ViewerVisible: true);
        var state = new EBookPdfFitCarryState();
        state.ObservePresentation(identity);
        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Page,
            identity,
            fits: true));

        state.ObservePresentation(identity);
        Assert.Equal(EBookPdfFitMode.Page, state.CurrentMode);
        state.ObservePresentation(identity with
        {
            PageIndex = 2,
            Image = new object()
        });
        Assert.Null(state.CurrentMode);

        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Width,
            identity,
            fits: true));
        state.ObservePresentation(identity with
        {
            SessionGeneration = 5
        });
        Assert.Null(state.CurrentMode);

        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Width,
            identity,
            fits: true));
        state.ObservePresentation(identity with
        {
            PageVisible = false
        });
        Assert.Null(state.CurrentMode);

        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Width,
            identity,
            fits: true));
        state.Reset();
        Assert.Null(state.CurrentMode);
    }

    [Fact]
    public void An_actual_pointer_zoom_delta_cancels_carry_even_if_it_returns_to_the_same_value()
    {
        Guid assetId = Guid.NewGuid();
        var identity = new EBookPdfZoomPresentationIdentity(
            assetId,
            SessionGeneration: 6,
            PageIndex: 0,
            new object(),
            PageVisible: true,
            ViewerVisible: true);
        var state = new EBookPdfFitCarryState();
        state.ObservePresentation(identity);
        Assert.True(state.RecordSuccessfulFit(
            EBookPdfFitMode.Width,
            identity,
            fits: true));
        EBookPdfFitCarryTicket ticket =
            state.CaptureCurrent(identity)!.Value;

        Assert.True(EBookPdfFitCarryState.IsUserZoomDelta(
            observedZoom: 1.2,
            baselineZoom: 1f));
        Assert.True(EBookPdfFitCarryState.IsUserZoomDelta(
            observedZoom: 1.5,
            baselineZoom: 1.0));
        state.CancelForManualZoom();
        Assert.False(EBookPdfFitCarryState.IsUserZoomDelta(
            observedZoom: 1.0,
            baselineZoom: 1f));

        Assert.Null(state.CurrentMode);
        Assert.False(state.IsCurrent(ticket, identity));
    }

    [Fact]
    public void Fit_settlement_requires_the_observed_target_and_geometry_with_one_retry()
    {
        Assert.True(PdfReaderZoomPolicy.IsObservedZoomAtTarget(
            observedZoom: 1.5005,
            targetZoom: 1.5f));
        Assert.False(PdfReaderZoomPolicy.IsObservedZoomAtTarget(
            observedZoom: 1.502,
            targetZoom: 1.5f));

        Assert.Equal(
            PdfReaderFitSettlementAction.Retry,
            PdfReaderZoomPolicy.DecideAfterFitObservation(
                targetZoomObserved: false,
                geometryFits: true,
                viewRequestsIssued: 1,
                maximumViewRequests: 2));
        Assert.Equal(
            PdfReaderFitSettlementAction.Retry,
            PdfReaderZoomPolicy.DecideAfterFitObservation(
                targetZoomObserved: true,
                geometryFits: false,
                viewRequestsIssued: 1,
                maximumViewRequests: 2));
        Assert.Equal(
            PdfReaderFitSettlementAction.Settle,
            PdfReaderZoomPolicy.DecideAfterFitObservation(
                targetZoomObserved: true,
                geometryFits: true,
                viewRequestsIssued: 1,
                maximumViewRequests: 2));
        Assert.Equal(
            PdfReaderFitSettlementAction.Settle,
            PdfReaderZoomPolicy.DecideAfterFitObservation(
                targetZoomObserved: false,
                geometryFits: true,
                viewRequestsIssued: 2,
                maximumViewRequests: 2));
        Assert.Equal(
            PdfReaderFitSettlementAction.Settle,
            PdfReaderZoomPolicy.DecideAfterFitObservation(
                targetZoomObserved: true,
                geometryFits: false,
                viewRequestsIssued: 2,
                maximumViewRequests: 2));
    }

    [Fact]
    public void Manual_zoom_invalidates_a_pending_rotated_fit_before_it_can_publish()
    {
        Guid assetId = Guid.NewGuid();
        var identity = new EBookPdfZoomPresentationIdentity(
            assetId,
            SessionGeneration: 8,
            PageIndex: 0,
            new object(),
            PageVisible: true,
            ViewerVisible: true);
        var carry = new EBookPdfFitCarryState();
        carry.ObservePresentation(identity);
        Assert.True(carry.RecordSuccessfulFit(
            EBookPdfFitMode.Page,
            identity,
            fits: true));
        EBookPdfFitCarryTicket ticket =
            Assert.IsType<EBookPdfFitCarryTicket>(
                carry.CaptureCurrent(identity));

        var requests = new EBookPdfFitRequestState();
        long rotatedFit = requests.Begin();
        Assert.True(requests.IsActive(rotatedFit));

        carry.CancelForManualZoom();
        requests.Cancel();

        Assert.False(carry.IsCurrent(ticket, identity));
        Assert.Null(carry.CaptureCurrent(identity));
        Assert.False(requests.IsActive(rotatedFit));
        Assert.False(requests.IsCompletionCurrent(rotatedFit));
        Assert.False(requests.TryClaimCompletion(rotatedFit));
    }

    [Fact]
    public void A_claimed_fit_completion_is_invalidated_by_reentrant_cancel_or_new_request()
    {
        var cancelled = new EBookPdfFitRequestState();
        long first = cancelled.Begin();
        Assert.True(cancelled.IsActive(first));
        Assert.True(cancelled.TryClaimCompletion(first));
        Assert.True(cancelled.IsCompletionCurrent(first));
        Assert.False(cancelled.TryClaimCompletion(first));

        cancelled.Cancel();
        Assert.False(cancelled.IsCompletionCurrent(first));
        Assert.False(cancelled.IsQuiescentAt(first));

        var replaced = new EBookPdfFitRequestState();
        long oldRequest = replaced.Begin();
        Assert.False(replaced.IsQuiescentAt(oldRequest));
        Assert.True(replaced.TryClaimCompletion(oldRequest));
        Assert.True(replaced.IsCompletionCurrent(oldRequest));
        long quiescentBeforeReapply = replaced.Generation;
        Assert.True(replaced.IsQuiescentAt(quiescentBeforeReapply));

        long newRequest = replaced.Begin();
        Assert.False(replaced.IsCompletionCurrent(oldRequest));
        Assert.False(replaced.IsQuiescentAt(
            quiescentBeforeReapply));
        Assert.True(replaced.IsActive(newRequest));
        Assert.True(replaced.TryClaimCompletion(newRequest));
        Assert.True(replaced.IsCompletionCurrent(newRequest));
    }

    [Fact]
    public void A_completed_rotation_generation_is_invalidated_by_a_new_rotation_or_user_gesture()
    {
        var state = new PdfReaderRotationRequestState();
        long first = state.Begin();
        Assert.False(state.IsCompletionCurrent(first));
        Assert.True(state.TryComplete(first));
        Assert.True(state.IsCompletionCurrent(first));

        long second = state.Begin();
        Assert.False(state.IsCompletionCurrent(first));
        Assert.True(state.IsCurrent(second));
        state.Cancel();
        Assert.False(state.IsCurrent(second));
    }

    [Fact]
    public void An_accepted_fit_target_cannot_leak_into_stable_zoom_or_the_next_page_restore()
    {
        Guid assetId = Guid.NewGuid();
        object firstImage = new();
        var firstIdentity = new EBookPdfZoomPresentationIdentity(
            assetId,
            SessionGeneration: 3,
            PageIndex: 0,
            firstImage,
            PageVisible: true,
            ViewerVisible: true);
        var state = new EBookPdfZoomRetentionState();
        _ = state.ObservePresentation(firstIdentity);
        _ = state.AcceptUserZoom(1.5f);
        Assert.True(state.ObserveFinalVisibleZoom(1.5f));
        Assert.Equal(1.5f, state.StableZoom);

        state.BeginFitZoom(
            targetZoom: 2.25f,
            observedZoom: 1.5f);
        Assert.True(state.HasPendingFitZoom);
        Assert.Equal(1.5f, state.StableZoom);
        Assert.False(state.ObserveFinalVisibleZoom(1.5f));
        Assert.Equal(1.5f, state.StableZoom);

        Assert.True(state.CancelPendingFitZoom());
        Assert.False(state.HasPendingFitZoom);
        Assert.Equal(1.5f, state.StableZoom);

        var nextIdentity = firstIdentity with
        {
            PageIndex = 1,
            Image = new object()
        };
        var nextTicket = state.ObservePresentation(nextIdentity);
        Assert.True(state.TryBeginRestore(
            nextTicket,
            nextIdentity,
            out float restoredZoom));
        Assert.Equal(1.5f, restoredZoom);
        Assert.False(state.ObserveFinalVisibleZoom(1f));
        Assert.Equal(1.5f, state.StableZoom);
        Assert.True(state.ObserveFinalVisibleZoom(1.5f));
        Assert.Equal(1.5f, state.StableZoom);
        Assert.False(state.CancelPendingFitZoom());
    }

    [Fact]
    public void A_finished_fit_commits_only_the_observed_zoom_and_supersedes_an_unobserved_manual_target()
    {
        Guid assetId = Guid.NewGuid();
        object image = new();
        var identity = new EBookPdfZoomPresentationIdentity(
            assetId,
            SessionGeneration: 5,
            PageIndex: 0,
            image,
            PageVisible: true,
            ViewerVisible: true);
        var state = new EBookPdfZoomRetentionState();
        _ = state.ObservePresentation(identity);

        _ = state.AcceptUserZoom(2f);
        Assert.Equal(2f, state.StableZoom);
        state.BeginFitZoom(
            targetZoom: 1.25f,
            observedZoom: 1f);
        Assert.Equal(1f, state.StableZoom);
        Assert.True(state.HasPendingFitZoom);

        state.ConfirmFitZoom(observedZoom: 1.2f);
        Assert.False(state.HasPendingFitZoom);
        Assert.Equal(1.2f, state.StableZoom);
        Assert.True(state.ObserveFinalVisibleZoom(1.2f));

        var hidden = state.ObservePresentation(identity with
        {
            PageVisible = false
        });
        Assert.False(state.TryBeginRestore(hidden, identity with
        {
            PageVisible = false
        }, out _));
        var nextIdentity = identity with
        {
            PageIndex = 1,
            Image = new object()
        };
        var nextTicket = state.ObservePresentation(nextIdentity);
        Assert.True(state.TryBeginRestore(
            nextTicket,
            nextIdentity,
            out float restoredZoom));
        Assert.Equal(1.2f, restoredZoom);
    }
}
