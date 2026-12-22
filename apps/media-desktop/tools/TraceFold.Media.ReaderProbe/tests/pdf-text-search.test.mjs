import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import {fileURLToPath, pathToFileURL} from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, "../../../../..");
const fixtureDirectory = process.argv[2];
if (!fixtureDirectory || !path.isAbsolute(fixtureDirectory)) {
  console.error(
    "Usage: node --experimental-vm-modules pdf-text-search.test.mjs <absolute-fixture-directory>",
  );
  process.exit(2);
}

const pdfjsEntry = path.join(
  root,
  ".cache/reader-p1/packages/pdfjs-dist/legacy/build/pdf.mjs",
);
const pdfjs = await import(pathToFileURL(pdfjsEntry).href);
const textPdf = await fs.promises.readFile(
  path.join(fixtureDirectory, "text.pdf"),
);
const imageOnlyPdf = await fs.promises.readFile(
  path.join(fixtureDirectory, "image-only.pdf"),
);

async function openPdf(bytes) {
  const assetUrl = (name) =>
    `${path.join(root, ".cache/reader-p1/packages/pdfjs-dist", name).replaceAll("\\", "/")}/`;
  const loadingTask = pdfjs.getDocument({
    data: new Uint8Array(bytes),
    cMapUrl: assetUrl("cmaps"),
    cMapPacked: true,
    standardFontDataUrl: assetUrl("standard_fonts"),
    wasmUrl: assetUrl("wasm"),
    iccUrl: assetUrl("iccs"),
    useWorkerFetch: false,
    isEvalSupported: false,
    disableFontFace: true,
    useSystemFonts: false,
    disableAutoFetch: true,
    disableStream: true,
    enableXfa: false,
    verbosity: 0,
  });
  return {loadingTask, document: await loadingTask.promise};
}

function createElement(tag) {
  return {
    tag,
    children: [],
    dataset: {},
    attributes: {},
    className: "",
    textContent: "",
    type: "",
    append(...values) {
      this.children.push(...values);
    },
    replaceChildren(...values) {
      this.children = [...values];
    },
    setAttribute(name, value) {
      this.attributes[name] = value;
    },
  };
}

const context = vm.createContext({URL, console, setTimeout, clearTimeout});
const indexSource = await fs.promises.readFile(
  path.join(here, "../web/pdf-text-index.js"),
  "utf8",
);
const indexModule = new vm.SourceTextModule(indexSource, {
  context,
  identifier: "pdf-text-index.js",
});
await indexModule.link(() => {
  throw new Error("The PDF text index module must not import another module.");
});
await indexModule.evaluate();
const {
  buildPdfTextIndex,
  describePdfTextMatchLocation,
  navigatePdfTextHit,
  renderPdfTextSearchResults,
  searchPdfTextIndex,
} = indexModule.namespace;

const pdfjsStub = new vm.SyntheticModule(
  ["GlobalWorkerOptions", "getDocument", "TextLayer", "version"],
  function () {
    this.setExport("GlobalWorkerOptions", {workerSrc: ""});
    this.setExport("getDocument", pdfjs.getDocument);
    this.setExport("TextLayer", class {
      static cleanup() {}
    });
    this.setExport("version", pdfjs.version);
  },
  {context, identifier: "pdfjs-stub"},
);
const readerSource = await fs.promises.readFile(
  path.join(here, "../web/pdf.js"),
  "utf8",
);
const readerModule = new vm.SourceTextModule(readerSource, {
  context,
  identifier: "pdf.js",
});
await readerModule.link((specifier) => {
  if (specifier === "/vendor/pdfjs/build/pdf.mjs") return pdfjsStub;
  if (specifier === "/app/pdf-text-index.js") return indexModule;
  throw new Error(`Unexpected PdfReader import: ${specifier}`);
});
await readerModule.evaluate();
const {PdfReader} = readerModule.namespace;

const textOpened = await openPdf(textPdf);
let imageResult;
try {
  const labels = await textOpened.document.getPageLabels();
  const index = await buildPdfTextIndex(textOpened.document, labels);
  const result = searchPdfTextIndex(index, "source page 3");
  assert.equal(result.matchPageCount, 1);
  assert.equal(result.pages, 3);
  assert.equal(result.textPages, 3);
  assert.equal(result.noTextPages, 0);
  assert.equal(result.ocr, false);
  const hit = result.hits[0];
  assert.equal(hit.pageIndex0, 2);
  assert.equal(hit.pageNumber1, 3);
  assert.equal(hit.pageLabel, "1");
  assert.equal(hit.labelOccurrences, 2);
  assert.equal(hit.labelIsUnique, false);
  assert.match(hit.snippet, /source page 3/i);
  assert.match(describePdfTextMatchLocation(hit), /physical page 3/);
  assert.match(describePdfTextMatchLocation(hit), /repeats on 2 pages/);

  const noHit = searchPdfTextIndex(index, "phrase-not-present");
  assert.equal(noHit.matchPageCount, 0);
  assert.equal(noHit.noTextPages, 0);
  const unicodeOffsetResult = searchPdfTextIndex({
    pages: [{
      pageIndex0: 0,
      pageNumber1: 1,
      pageLabel: null,
      labelOccurrences: null,
      labelIsUnique: null,
      textState: "ExtractableText",
      text: `${"İ".repeat(40)}目标${"。".repeat(50)}`,
    }],
  }, "目标");
  assert.equal(unicodeOffsetResult.hits[0].snippet.includes("目标"), true);
  assert.equal(
    unicodeOffsetResult.hits[0].snippet.indexOf("目标") >= 0,
    true,
  );
  assert.throws(
    () => searchPdfTextIndex(index, "x".repeat(129)),
    /1\.\.128/,
  );

  const container = createElement("div");
  let selected = null;
  const buttons = renderPdfTextSearchResults(
    container,
    result,
    (value) => {
      selected = value;
    },
    {createElement},
  );
  assert.equal(buttons.length, 1);
  assert.match(buttons[0].attributes["aria-label"], /physical page 3/i);
  assert.match(buttons[0].children[1].textContent, /source page 3/i);
  buttons[0].onclick();
  assert.equal(selected.pageIndex0, 2);

  const pageTexts = new Map(
    index.pages.map((page) => [page.pageIndex0, page.text]),
  );
  const productionReader = new PdfReader(
    {replaceChildren() {}},
    {id: "pdf-text", version: "a".repeat(64), type: "pdf"},
    () => {},
    () => {},
  );
  productionReader.doc = textOpened.document;
  productionReader.labels = labels;
  const rect = (left, top, width, height) => ({
    left,
    top,
    right: left + width,
    bottom: top + height,
    width,
    height,
  });
  const computedStyle = () => ({
    display: "block",
    visibility: "visible",
    opacity: "1",
  });
  const pageElement = {
    isConnected: true,
    ownerDocument: {defaultView: {getComputedStyle: computedStyle}},
    getBoundingClientRect: () => rect(0, 0, 600, 800),
    getClientRects: () => [rect(0, 0, 600, 800)],
    querySelector: () => canvasElement,
  };
  const canvasElement = {
    width: 600,
    height: 800,
    ownerDocument: {defaultView: {getComputedStyle: computedStyle}},
    getClientRects: () => [rect(0, 0, 600, 800)],
  };
  const surfaceElement = {
    getBoundingClientRect: () => rect(0, 0, 600, 800),
    contains: (value) => value === pageElement,
  };
  productionReader.surface = surfaceElement;
  productionReader.render = async function () {
    this.currentPageText = pageTexts.get(this.pageIndex0);
    this.viewport = {rotation: 0};
    this.pageElement = pageElement;
  };
  const productionResult = await productionReader.searchText("source page 3");
  const navigation = await navigatePdfTextHit(
    productionReader,
    productionResult.hits[0],
    productionResult.query,
  );
  assert.equal(navigation.actual.pageIndex0, 2);
  assert.equal(navigation.actual.pageNumber1, 3);
  assert.equal(navigation.matched, true);

  const bookmarkEvidence = await productionReader.goWithEvidence({
    format: "pdf",
    pageIndex0: 2,
    pageNumber1: 3,
    pageLabel: "1",
    zoom: 1,
    rotation: 0,
  });
  assert.equal(bookmarkEvidence.requestAccepted, true);
  assert.equal(bookmarkEvidence.matched, true);
  assert.equal(
    bookmarkEvidence.observation.source,
    "rendered-pdf-page",
  );
  assert.equal(
    bookmarkEvidence.observation.evidence.pageIndex0,
    2,
  );

  const badIndex = structuredClone(index.pages);
  badIndex[1].pageIndex0 = 0;
  badIndex[1].pageNumber1 = 1;
  assert.throws(
    () => searchPdfTextIndex({pages: badIndex}, "source page 3"),
    /Invalid PDF page-text index entry|Duplicate PDF page-text index entry/,
  );

  const imageOpened = await openPdf(imageOnlyPdf);
  try {
    const imageIndex = await buildPdfTextIndex(
      imageOpened.document,
      await imageOpened.document.getPageLabels(),
    );
    imageResult = searchPdfTextIndex(imageIndex, "source page 3");
    assert.equal(imageResult.matchPageCount, 0);
    assert.equal(imageResult.textPages, 0);
    assert.equal(imageResult.noTextPages, 1);
    assert.equal(imageResult.ocr, false);
  } finally {
    await imageOpened.document.cleanup();
    await imageOpened.loadingTask.destroy();
  }

  console.log(
    JSON.stringify({
      status: "Passed",
      hitPageIndex0: navigation.actual.pageIndex0,
      hitPageNumber1: navigation.actual.pageNumber1,
      duplicatePageLabel: hit.pageLabel,
      labelOccurrences: hit.labelOccurrences,
      noTextPages: imageResult.noTextPages,
      unicodeSnippetUsesOriginalOffsets: true,
      namedBookmarkPdfRestoreUsesRenderedPageEvidence: true,
      ocr: false,
    }),
  );
} finally {
  await textOpened.document.cleanup();
  await textOpened.loadingTask.destroy();
}
