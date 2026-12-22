import assert from "node:assert/strict";
import {
  BASE_RENDER_SCALE,
  MAX_CANVAS_AREA,
  MAX_CANVAS_SIDE,
  normalizeZoomPercent,
  planCanvasDimensions,
  renderScaleForZoom,
} from "../web/proofread-zoom.js";

assert.equal(BASE_RENDER_SCALE, 1.2);
assert.equal(normalizeZoomPercent("100"), 100);
assert.equal(normalizeZoomPercent(150), 150);
assert.equal(normalizeZoomPercent("200"), 200);
assert.equal(normalizeZoomPercent("125"), 100);
assert.equal(normalizeZoomPercent("bad", 150), 150);
assert.equal(renderScaleForZoom(100), 1.2);
assert.equal(renderScaleForZoom(150), 1.8);
assert.equal(renderScaleForZoom(200), 2.4);

assert.deepEqual(
  planCanvasDimensions({width: 600, height: 800}, 2),
  {
    ratio: 2,
    cssWidth: 600,
    cssHeight: 800,
    canvasWidth: 1200,
    canvasHeight: 1600,
  },
);
assert.equal(
  planCanvasDimensions({width: 100, height: 100}, 4).ratio,
  2,
);

for (const viewport of [
  {width: MAX_CANVAS_SIDE + 1, height: 100},
  {width: 100, height: MAX_CANVAS_SIDE + 1},
  {width: 5000, height: 5000},
  {width: Number.NaN, height: 100},
  {width: 0, height: 100},
]) {
  assert.throws(
    () => planCanvasDimensions(viewport, 2),
    /viewport|budget/i,
  );
}
assert.ok(MAX_CANVAS_AREA < Number.MAX_SAFE_INTEGER);

console.log(JSON.stringify({
  status: "Passed",
  defaultWidth: 1200,
  defaultHeight: 1600,
  scales: [1.2, 1.8, 2.4],
  sideBudget: MAX_CANVAS_SIDE,
  areaBudget: MAX_CANVAS_AREA,
}));
