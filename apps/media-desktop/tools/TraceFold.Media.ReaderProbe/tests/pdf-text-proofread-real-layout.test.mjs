import assert from "node:assert/strict";
import { promises as fs } from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import {
  mapPdfTextSearchHitToItems,
  searchProofreadPages,
} from "../web/proofread-search.js";

const [pdfjsEntry, pdfPath, extractionPath] = process.argv.slice(2);
if (
  !pdfjsEntry
  || !path.isAbsolute(pdfjsEntry)
  || !pdfPath
  || !path.isAbsolute(pdfPath)
  || !extractionPath
  || !path.isAbsolute(extractionPath)
) {
  throw new Error(
    "Usage: node pdf-text-proofread-real-layout.test.mjs "
    + "<absolute-pdfjs-entry> <absolute-pdf> <absolute-extraction>",
  );
}

const pdfjs = await import(pathToFileURL(pdfjsEntry).href);
assert.equal(typeof pdfjs.TextLayer, "function");
assert.equal(typeof pdfjs.setLayerDimensions, "function");
assert.equal(typeof pdfjs.Util?.transform, "function");

const [pdfBytes, extractionBytes] = await Promise.all([
  fs.readFile(pdfPath),
  fs.readFile(extractionPath),
]);
const extraction = JSON.parse(extractionBytes.toString("utf8"));
const pdfjsRoot = path.resolve(path.dirname(pdfjsEntry), "../..");
const assetUrl = (name) =>
  `${path.join(pdfjsRoot, name).replaceAll("\\", "/")}/`;
const loadingTask = pdfjs.getDocument({
  data: new Uint8Array(pdfBytes),
  cMapUrl: assetUrl("cmaps"),
  cMapPacked: true,
  standardFontDataUrl: assetUrl("standard_fonts"),
  wasmUrl: assetUrl("wasm"),
  iccUrl: assetUrl("iccs"),
  disableAutoFetch: true,
  disableStream: true,
  isEvalSupported: false,
  useSystemFonts: true,
});
let document;
try {
  document = await loadingTask.promise;
  let mappedHits = 0;
  let transformedItems = 0;
  for (const extractedPage of extraction.pages ?? []) {
    if (extractedPage.textState !== "ExtractableText") continue;
    const query = String(extractedPage.text ?? "")
      .split(/\s+/u)
      .find((value) => value.length >= 4);
    if (!query) continue;
    const search = searchProofreadPages(
      [extractedPage],
      [],
      query,
      {maxResults: 1},
    );
    const hit = search.hits[0];
    if (!hit) continue;
    const page = await document.getPage(extractedPage.pageNumber1);
    const textContent = await page.getTextContent();
    const mapping = mapPdfTextSearchHitToItems(
      textContent.items,
      extractedPage.text,
      hit,
    );
    assert.equal(mapping.status, "mapped");
    mappedHits += 1;

    const stringItems = textContent.items.filter(
      (item) => typeof item?.str === "string",
    );
    const selected = stringItems[
      mapping.items[0].stringItemOrdinal
    ];
    assert.ok(selected);
    const narrowViewport = page.getViewport({scale: 1.2});
    const largeViewport = page.getViewport({scale: 2.4});
    assert.equal(narrowViewport.userUnit, largeViewport.userUnit);
    assert.ok(Number.isFinite(narrowViewport.userUnit));
    assert.equal(narrowViewport.rotation, page.rotate);
    const narrow = pdfjs.Util.transform(
      narrowViewport.transform,
      selected.transform,
    );
    const large = pdfjs.Util.transform(
      largeViewport.transform,
      selected.transform,
    );
    const narrowHeight = Math.hypot(narrow[2], narrow[3]);
    const largeHeight = Math.hypot(large[2], large[3]);
    assert.ok(narrowHeight > 0);
    assert.ok(largeHeight > narrowHeight);
    assert.ok(
      Math.abs(
        largeHeight / narrowHeight
        - largeViewport.scale / narrowViewport.scale,
      ) < 1e-6,
    );
    transformedItems += 1;
    page.cleanup();
  }
  assert.ok(mappedHits >= 1);
  assert.equal(transformedItems, mappedHits);
  console.log(JSON.stringify({
    status: "Passed",
    pdfjsVersion: pdfjs.version,
    mappedHits,
    transformedItems,
    textLayerExported: true,
    setLayerDimensionsExported: true,
    sameViewportSupportsUserUnitAndRotation: true,
  }));
} finally {
  await document?.cleanup?.().catch(() => {});
  await loadingTask.destroy().catch(() => {});
}
