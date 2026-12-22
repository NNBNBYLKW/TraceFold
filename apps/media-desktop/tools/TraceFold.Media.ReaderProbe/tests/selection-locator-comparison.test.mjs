import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { createHash } from "node:crypto";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, "../../../../..");
const pdfPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/pdf.js");
const epubPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/epub.js");
const fixtureRoot = path.join(root, ".cache/reader-p1/fixtures/v1");
const fixtureCatalog = JSON.parse(
  fs.readFileSync(path.join(fixtureRoot, "fixtures.json"), "utf8"));
const context = vm.createContext({
  URL,
  console,
  setTimeout,
  clearTimeout
});

function assert(condition, message) {
  if (!condition) throw new Error(message);
}

function loadFixture(id) {
  const entry = fixtureCatalog.find((candidate) => candidate.id === id);
  assert(entry, `Missing fixture catalog entry: ${id}`);
  const bytes = fs.readFileSync(path.join(fixtureRoot, entry.file));
  const sha256 = createHash("sha256").update(bytes).digest("hex");
  assert(bytes.length === entry.bytes, `Fixture byte mismatch: ${id}`);
  assert(sha256 === entry.sha256, `Fixture SHA mismatch: ${id}`);
  return {
    ...entry,
    version: entry.sha256,
    url: `https://book.test/${entry.sha256.slice(0, 16)}/${entry.file}`
  };
}

const pdfFixture = loadFixture("pdf-text");
const epubFixture = loadFixture("epub-horizontal");

const pdfGlobalWorkerOptions = {};
class FakeTextLayer {
  static cleanup() {}
}
const pdfStub = new vm.SyntheticModule(
  ["GlobalWorkerOptions", "TextLayer"],
  function () {
    this.setExport("GlobalWorkerOptions", pdfGlobalWorkerOptions);
    this.setExport("TextLayer", FakeTextLayer);
  },
  { context, identifier: "stub-pdf" });

class FakeLocator {
  constructor(value) {
    this.value = value;
  }
  serialize() {
    return this.value;
  }
}
class FakeLink {
  constructor(value) {
    this.value = value;
  }
}
class FakeHttpFetcher {
  constructor(_options, base) {
    this.base = base;
  }
  get(link) {
    assert(
      link.value.href === "manifest.json",
      "Unexpected manifest link.");
    return {
      readAsJSON: async () => ({
        readingOrder: [
          { href: "EPUB/chapter01.xhtml" },
          { href: "EPUB/chapter02.xhtml" }
        ]
      })
    };
  }
  close() {}
}
class FakeManifest {
  static deserialize(value) {
    assert(value.readingOrder.length === 2, "Unexpected manifest.");
    return { setSelfLink() {} };
  }
}
class FakePublication {
  constructor() {}
  async positionsFromManifest() {
    return Array.from({ length: 16 }, (_, index) => index + 1);
  }
}
class FakeEpubPreferences {
  constructor(value) {
    this.value = value;
  }
}
class FakeEpubNavigator {
  constructor(_surface, _publication, listeners, positions, initial) {
    this.listeners = listeners;
    this.positions = positions;
    this.currentLocator = initial ?? new FakeLocator({
      href: "EPUB/chapter01.xhtml",
      type: "application/xhtml+xml",
      locations: {
        fragments: ["p004"],
        progression: 0.25,
        position: 4
      }
    });
    this.layout = "reflowable";
  }
  async load() {
    return true;
  }
  async go(_locator, _animated, callback) {
    callback(true);
  }
  goForward(_animated, callback) {
    callback(true);
  }
  goBackward(_animated, callback) {
    callback(true);
  }
  async submitPreferences() {}
  async destroy() {}
}
const epubStub = new vm.SyntheticModule(
  [
    "EpubNavigator",
    "EpubPreferences",
    "HttpFetcher",
    "Link",
    "Locator",
    "Manifest",
    "Publication"
  ],
  function () {
    this.setExport("EpubNavigator", FakeEpubNavigator);
    this.setExport("EpubPreferences", FakeEpubPreferences);
    this.setExport("HttpFetcher", FakeHttpFetcher);
    this.setExport("Link", FakeLink);
    this.setExport("Locator", {
      deserialize: (value) => new FakeLocator(value)
    });
    this.setExport("Manifest", FakeManifest);
    this.setExport("Publication", FakePublication);
  },
  { context, identifier: "stub-epub" });

let selectedText = "";
let anchorNode = {};
let focusNode = {};
const pageElement = {
  contains(value) {
    return value === anchorNode || value === focusNode;
  },
  getBoundingClientRect() {
    return { x: 10, y: 20, width: 200, height: 100 };
  }
};
const range = {
  getClientRects() {
    return [
      { x: 20, y: 40, width: 50, height: 10 },
      { x: 60, y: 50, width: 100, height: 20 }
    ];
  }
};
const selection = {
  rangeCount: 1,
  anchorNode,
  focusNode,
  toString: () => selectedText,
  getRangeAt: () => range
};
const document = {
  getSelection: () => selection,
  addEventListener() {},
  removeEventListener() {}
};
const window = { devicePixelRatio: 2 };
context.document = document;
context.window = window;

const pdfTextIndexPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/pdf-text-index.js",
);
const pdfTextIndexModule = new vm.SourceTextModule(
  fs.readFileSync(pdfTextIndexPath, "utf8"),
  {context, identifier: pdfTextIndexPath},
);
await pdfTextIndexModule.link(() => {
  throw new Error("PDF text index must not import another module.");
});
await pdfTextIndexModule.evaluate();
const pdfSource = fs.readFileSync(pdfPath, "utf8");
const pdfModule = new vm.SourceTextModule(pdfSource, {
  context,
  identifier: pdfPath
});
await pdfModule.link((specifier) => {
  if (specifier === "/vendor/pdfjs/build/pdf.mjs") return pdfStub;
  if (specifier === "/app/pdf-text-index.js") return pdfTextIndexModule;
  throw new Error(`Unexpected PDF import: ${specifier}`);
});
await pdfModule.evaluate();

const PdfReader = pdfModule.namespace.PdfReader;
const pdfEvents = [];
const pdfReader = new PdfReader(
  {},
  pdfFixture,
  (kind, data) => pdfEvents.push({ kind, data }),
  () => {});
pdfReader.pageIndex0 = 2;
pdfReader.zoom = 1.5;
pdfReader.labels = ["i", "1", "2"];
pdfReader.viewport = { rotation: 90 };
pdfReader.pageElement = pageElement;
selectedText = "Selected CJK text";
pdfReader.selection();
const pdfSelection = pdfEvents.find((entry) => entry.kind === "selection");
assert(pdfSelection, "PDF selection event missing.");
assert(
  pdfSelection.data.text === "Selected CJK text",
  "PDF selection text mismatch.");
assert(
  JSON.stringify(pdfSelection.data.locator) ===
    JSON.stringify(pdfReader.locator()),
  "PDF selection locator must identify the current page.");
assert(
  pdfSelection.data.locator.pageIndex0 === 2
    && pdfSelection.data.locator.pageNumber1 === 3
    && pdfSelection.data.locator.rotation === 90,
  "PDF selection locator lost page or rotation identity.");
assert(
  JSON.stringify(pdfSelection.data.normalizedRects) === JSON.stringify([
    { x: 0.05, y: 0.2, width: 0.25, height: 0.1 },
    { x: 0.25, y: 0.3, width: 0.5, height: 0.2 }
  ]),
  "PDF selection rectangles are not viewport-normalized.");

const epubSource = fs.readFileSync(epubPath, "utf8");
const epubModule = new vm.SourceTextModule(epubSource, {
  context,
  identifier: epubPath
});
await epubModule.link((specifier) => {
  if (specifier === "/vendor/readium.js") return epubStub;
  throw new Error(`Unexpected EPUB import: ${specifier}`);
});
await epubModule.evaluate();

const EpubReader = epubModule.namespace.EpubReader;
const epubEvents = [];
const epubReader = new EpubReader(
  {},
  epubFixture,
  (kind, data) => epubEvents.push({ kind, data }),
  () => {});
await epubReader.open();
const selectedLocator = {
  href: "EPUB/chapter02.xhtml",
  type: "application/xhtml+xml",
  locations: {
    fragments: ["p009"],
    progression: 0.5,
    position: 9
  }
};
epubReader.navigator.listeners.textSelected({
  text: "第2章选中文本",
  locator: new FakeLocator(selectedLocator),
  x: 12,
  y: 18,
  width: 90,
  height: 24
});
const epubSelection = epubEvents.find((entry) => entry.kind === "selection");
assert(epubSelection, "EPUB selection event missing.");
assert(
  epubSelection.data.text === "第2章选中文本",
  "EPUB selection text mismatch.");
assert(
  epubSelection.data.locator.readium.href === "EPUB/chapter02.xhtml"
    && epubSelection.data.locator.readium.locations.position === 9,
  "EPUB selection locator must come from the selected text, not positions total.");
assert(
  epubSelection.data.locatorSource === "selection.locator"
    && epubSelection.data.locatorCapability
      === "href+fragment+position+progression",
  "EPUB selection must state its source and available locator fields.");
assert(
  epubSelection.data.locator.readium.locations.position
    !== epubReader.positions.length,
  "EPUB positions total must not masquerade as the selected location.");
assert(
  epubSelection.data.frameRect.x === 12
    && epubSelection.data.frameRect.width === 90,
  "EPUB frame-relative selection geometry mismatch.");

const hrefOnlyLocator = {
  href: "EPUB/chapter02.xhtml",
  type: "application/xhtml+xml",
  text: { highlight: "chapter-only selected text" }
};
epubReader.navigator.listeners.textSelected({
  text: "chapter-only selected text",
  locator: new FakeLocator(hrefOnlyLocator),
  x: 5,
  y: 6,
  width: 7,
  height: 8
});
const hrefOnlySelection = epubEvents
  .filter((entry) => entry.kind === "selection")
  .at(-1);
assert(
  hrefOnlySelection.data.locatorSource === "selection.locator"
    && hrefOnlySelection.data.locatorCapability === "href-only"
    && hrefOnlySelection.data.locator.readium.href
      === "EPUB/chapter02.xhtml"
    && hrefOnlySelection.data.locator.readium.locations === undefined,
  "Real Readium href-only selection must not invent paragraph fields.");

epubReader.navigator.listeners.textSelected({
  text: "fallback current locator",
  locator: null,
  x: 1,
  y: 2,
  width: 3,
  height: 4
});
const fallbackSelection = epubEvents
  .filter((entry) => entry.kind === "selection")
  .at(-1);
assert(
  fallbackSelection.data.locator.readium.href === "EPUB/chapter01.xhtml"
    && fallbackSelection.data.locator.readium.locations.position === 4
    && fallbackSelection.data.locatorSource === "currentLocator.fallback",
  "EPUB selection fallback must use and identify the current locator.");

console.log(JSON.stringify({
  schema: "tracefold-p1-selection-locator-comparison",
  schemaVersion: 1,
  passed: true,
  cases: {
    pdfSelectionCarriesCurrentPageAndRotation: true,
    pdfSelectionRectsAreNormalized: true,
    epubSelectionUsesSelectedLocatorNotPositionsTotal: true,
    epubHrefOnlySelectionDoesNotInventLocations: true,
    epubSelectionFallbackUsesCurrentLocator: true
  },
  contrast: {
    pdfSelectionLocator: pdfSelection.data.locator,
    epubSelectionLocator: epubSelection.data.locator.readium,
    epubHrefOnlySelectionLocator: hrefOnlySelection.data.locator.readium,
    epubPositionsTotal: epubReader.positions.length
  },
  fixturePins: [pdfFixture, epubFixture].map((fixture) => ({
    id: fixture.id,
    file: fixture.file,
    bytes: fixture.bytes,
    sha256: fixture.sha256
  })),
  boundary: "Actual ReaderProbe engine modules with synthetic DOM/Readium adapters; no WebView or native bridge execution."
}, null, 2));
