export const BASE_RENDER_SCALE = 1.2;
export const DEFAULT_ZOOM_PERCENT = 100;
export const ZOOM_PERCENTS = Object.freeze([100, 150, 200]);
export const MAX_CANVAS_SIDE = 8192;
export const MAX_CANVAS_AREA = 32_000_000;

export function normalizeZoomPercent(value, fallback = DEFAULT_ZOOM_PERCENT) {
  const number = Number(value);
  return ZOOM_PERCENTS.includes(number) ? number : fallback;
}

export function renderScaleForZoom(zoomPercent) {
  return BASE_RENDER_SCALE
    * normalizeZoomPercent(zoomPercent) / 100;
}

export function planCanvasDimensions(viewport, devicePixelRatio) {
  const cssWidth = Number(viewport?.width);
  const cssHeight = Number(viewport?.height);
  if (
    !Number.isFinite(cssWidth)
    || !Number.isFinite(cssHeight)
    || cssWidth <= 0
    || cssHeight <= 0
  ) {
    throw new Error("PDF page viewport is invalid.");
  }
  const ratio = Math.min(
    Math.max(1, Number(devicePixelRatio) || 1),
    2,
  );
  const canvasWidth = Math.ceil(cssWidth * ratio);
  const canvasHeight = Math.ceil(cssHeight * ratio);
  if (
    cssWidth > MAX_CANVAS_SIDE
    || cssHeight > MAX_CANVAS_SIDE
    || canvasWidth > MAX_CANVAS_SIDE
    || canvasHeight > MAX_CANVAS_SIDE
    || canvasWidth * canvasHeight > MAX_CANVAS_AREA
  ) {
    const error = new Error("PDF page exceeds the local preview budget.");
    error.code = "render_budget_exceeded";
    throw error;
  }
  return {
    ratio,
    cssWidth,
    cssHeight,
    canvasWidth,
    canvasHeight,
  };
}
