import assert from "node:assert/strict";
import { promises as fs } from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import {
  planCanvasDimensions,
  renderScaleForZoom,
} from "../web/proofread-zoom.js";

if (
  !process.argv[2]
  || !path.isAbsolute(process.argv[2])
  || !process.argv[3]
  || !path.isAbsolute(process.argv[3])
) {
  throw new Error(
    "Usage: node pdf-pinned-viewport.test.mjs <absolute-pdf-js-module> <absolute-pdf>",
  );
}

const pdfjs = await import(pathToFileURL(process.argv[2]).href);
const pdfPath = process.argv[3];
const data = new Uint8Array(await fs.readFile(pdfPath));
const packageRoot = path.resolve(
  path.dirname(process.argv[2]),
  "../..",
);
const loadingTask = pdfjs.getDocument({
  data,
  disableWorker: true,
  isEvalSupported: false,
  useSystemFonts: true,
  cMapUrl: pathToFileURL(
    path.join(packageRoot, "cmaps") + path.sep,
  ).href,
  cMapPacked: true,
  standardFontDataUrl: pathToFileURL(
    path.join(packageRoot, "standard_fonts") + path.sep,
  ).href,
});
const document = await loadingTask.promise;
try {
  assert.equal(document.numPages, 3);
  const page = await document.getPage(3);
  const viewports = {};
  for (const percent of [100, 150, 200]) {
    const viewport = page.getViewport({
      scale: renderScaleForZoom(percent),
    });
    const dimensions = planCanvasDimensions(viewport, 2);
    viewports[percent] = {
      scale: renderScaleForZoom(percent),
      cssWidth: viewport.width,
      cssHeight: viewport.height,
      canvasWidth: dimensions.canvasWidth,
      canvasHeight: dimensions.canvasHeight,
    };
  }
  assert.ok(
    viewports[150].cssWidth > viewports[100].cssWidth,
  );
  assert.ok(
    viewports[200].cssWidth > viewports[150].cssWidth,
  );
  assert.ok(
    Math.abs(
      viewports[200].cssWidth / viewports[100].cssWidth - 2,
    ) < 1e-9,
  );
  const text = await page.getTextContent();
  const joined = text.items
    .map((item) => item.str ?? "")
    .join(" ");
  assert.match(joined, /Offline PDF sample - source page 3/);

  console.log(JSON.stringify({
    status: "Passed",
    pageCount: document.numPages,
    pageNumber1: 3,
    viewports,
    pageMarkerPresent: true,
    renderedPixels: "NotRun_NoNodeCanvasAdapter",
  }));
} finally {
  await loadingTask.destroy();
}
