import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, "../../../../..");
const probePath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/probe.js");

const config = {
  sessionId: "selection-restore-visible-test",
  fixtures: [
    {
      id: "pdf-text",
      type: "pdf",
      version: "a".repeat(64),
      title: "PDF",
      url: "https://book.test/abcdef0123456789/document.pdf"
    },
    {
      id: "epub-horizontal",
      type: "epub",
      version: "b".repeat(64),
      title: "EPUB",
      url: "https://book.test/fedcba9876543210/manifest.json"
    }
  ]
};

const elements = new Map();
function element(id) {
  if (!elements.has(id)) {
    elements.set(id, {
      id,
      value: "",
      textContent: "",
      disabled: false,
      dataset: {},
      onclick: null,
      onchange: null,
      children: [],
      get options() { return this.children; },
      replaceChildren(...values) {
        this.children = [...values];
      },
      append(value) {
        this.children.push(value);
      }
    });
  }
  return elements.get(id);
}
const buttonIds = [
  "open", "close", "previous", "next", "go-page", "capture",
  "restore", "restore-selection", "reopen", "observe", "sweep",
  "negative", "bookmark-add", "bookmark-restore", "bookmark-remove",
  "bookmark-reload-shell"
];
const document = {
  getElementById: element,
  createElement: (tag) => {
    const created = element("option-" + elements.size);
    created.tag = tag;
    return created;
  },
  querySelectorAll: (selector) =>
    selector === "button" ? buttonIds.map(element) : [],
  addEventListener() {},
  removeEventListener() {}
};
const sent = [];
const window = {
  addEventListener() {},
  chrome: {
    webview: {
      postMessage(message) {
        sent.push(structuredClone(message));
      }
    }
  }
};
const context = vm.createContext({
  window,
  document,
  fetch: async () => ({ json: async () => config }),
  performance: {
    now: () => 1,
    memory: undefined,
    getEntriesByType: () => []
  },
  console,
  setTimeout,
  clearTimeout
});

class FakePdfReader {
  static instances = [];
  constructor(surface, fixture, emit, status) {
    Object.assign(this, { surface, fixture, emit, status, disposed: 0 });
    this.current = {
      format: "pdf",
      pageIndex0: 0,
      pageNumber1: 1,
      pageLabel: "i",
      zoom: 1,
      rotation: 0
    };
    FakePdfReader.instances.push(this);
  }
  async open(locator) {
    if (locator) this.current = structuredClone(locator);
    return { engine: "fake-pdf", pages: 3 };
  }
  async go(locator) {
    this.current = {
      ...this.current,
      ...structuredClone(locator),
      pageNumber1: locator.pageIndex0 + 1
    };
  }
  locator() {
    return structuredClone(this.current);
  }
  emitSelection(text) {
    this.emit("selection", {
      locator: this.locator(),
      locatorSource: "selection.currentLocation",
      locatorCapability: "page+zoom+rotation",
      text,
      normalizedRects: [{ x: 0.1, y: 0.2, width: 0.3, height: 0.1 }],
      coordinates: "synthetic"
    });
  }
  async next(delta) {
    this.current.pageIndex0 = Math.max(
      0,
      Math.min(2, this.current.pageIndex0 + delta));
    this.current.pageNumber1 = this.current.pageIndex0 + 1;
  }
  async setZoom(value) {
    this.current.zoom = value;
  }
  async dispose() {
    this.disposed++;
  }
}

class FakeEpubReader {
  static instances = [];
  constructor(surface, fixture, emit, status) {
    Object.assign(this, { surface, fixture, emit, status, disposed: 0 });
    this.current = {
      format: "epub",
      readium: {
        href: "EPUB/chapter01.xhtml",
        type: "application/xhtml+xml",
        locations: { fragments: ["p001"], progression: 0, position: 1 }
      }
    };
    FakeEpubReader.instances.push(this);
  }
  async open(saved) {
    if (saved) this.current = structuredClone(saved);
    return { engine: "fake-epub", positions: 16 };
  }
  async go(saved) {
    const href = saved.readium?.href;
    const locations = saved.readium?.locations ?? (
      href === "EPUB/chapter02.xhtml"
        ? { fragments: ["p009"], progression: 0.5, position: 9 }
        : { fragments: ["p001"], progression: 0, position: 1 });
    this.current = {
      format: "epub",
      readium: {
        ...structuredClone(saved.readium),
        locations
      }
    };
  }
  locator() {
    return structuredClone(this.current);
  }
  emitSelection(
    text,
    locator = this.locator(),
    locatorSource = "selection.locator",
    locatorCapability = "href+fragment+position+progression") {
    this.emit("selection", {
      text,
      locator,
      locatorSource,
      locatorCapability,
      frameRect: { x: 10, y: 20, width: 80, height: 20 },
      coordinates: "synthetic"
    });
  }
  async next() {
    this.current = {
      format: "epub",
      readium: {
        href: "EPUB/chapter01.xhtml",
        type: "application/xhtml+xml",
        locations: { fragments: ["p008"], progression: 1, position: 8 }
      }
    };
  }
  async setZoom() {}
  async dispose() {
    this.disposed++;
  }
}

const pdfStub = new vm.SyntheticModule(
  ["PdfReader"],
  function () {
    this.setExport("PdfReader", FakePdfReader);
  },
  { context, identifier: "stub-pdf" });
const epubStub = new vm.SyntheticModule(
  ["EpubReader"],
  function () {
    this.setExport("EpubReader", FakeEpubReader);
  },
  { context, identifier: "stub-epub" });
const bookmarksStub = new vm.SyntheticModule(
  [
    "addNamedBookmark",
    "filterBookmarks",
    "readBookmarkDocument",
    "removeNamedBookmark",
  ],
  function () {
    this.setExport("addNamedBookmark", () => {
      throw new Error("bookmark mutation is not used by this regression");
    });
    this.setExport("filterBookmarks", () => []);
    this.setExport("readBookmarkDocument", () => ({
      schema: "tracefold.readerprobe.named-bookmarks",
      schemaVersion: 1,
      bookmarks: [],
    }));
    this.setExport("removeNamedBookmark", () => {
      throw new Error("bookmark mutation is not used by this regression");
    });
  },
  { context, identifier: "stub-bookmarks" });
const tocPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/toc.js",
);
const tocModule = new vm.SourceTextModule(fs.readFileSync(tocPath, "utf8"), {
  context,
  identifier: tocPath,
});
await tocModule.link(() => {
  throw new Error("TOC module must not import another module.");
});
await tocModule.evaluate();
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

const source = fs.readFileSync(probePath, "utf8");
const probeModule = new vm.SourceTextModule(source, {
  context,
  identifier: probePath
});
await probeModule.link((specifier) => {
  if (specifier === "/app/pdf.js") return pdfStub;
  if (specifier === "/app/epub.js") return epubStub;
  if (specifier === "/app/toc.js") return tocModule;
  if (specifier === "/app/pdf-text-index.js") return pdfTextIndexModule;
  if (specifier === "/app/bookmarks.js") return bookmarksStub;
  throw new Error(`Unexpected import: ${specifier}`);
});
await probeModule.evaluate();

function assert(condition, message) {
  if (!condition) throw new Error(message);
}
async function click(id) {
  const target = element(id);
  if (typeof target.onclick !== "function") {
    throw new Error(`Missing click handler: ${id}`);
  }
  await target.onclick();
}
function lastLocator(operation) {
  return sent.filter((entry) =>
    entry.kind === "locator" &&
    entry.data?.operation === operation).at(-1);
}
function legacyFullLocatorMatches(expected, actual) {
  if (!expected || !actual || expected.format !== actual.format) return false;
  if (expected.format === "pdf") {
    return expected.pageIndex0 === actual.pageIndex0 &&
      expected.zoom === actual.zoom &&
      expected.rotation === actual.rotation;
  }
  if (expected.format === "epub") {
    const a = expected.readium ?? {};
    const b = actual.readium ?? {};
    const al = a.locations ?? {};
    const bl = b.locations ?? {};
    return a.href === b.href &&
      JSON.stringify(al.fragments ?? []) ===
        JSON.stringify(bl.fragments ?? []) &&
      al.position === bl.position &&
      al.progression === bl.progression;
  }
  return false;
}

element("fixture").value = "pdf-text";
await click("open");
const stalePdfReader = FakePdfReader.instances.at(-1);
element("page").value = "3";
await click("go-page");
FakePdfReader.instances.at(-1).emitSelection("Selected PDF page three");
assert(
  element("selection-state").dataset.state === "captured" &&
    element("selection-state").textContent.includes(
      "Selected PDF page three") &&
    element("selection-state").textContent.includes("pageIndex0=2"),
  "PDF selection must be visible with text and page identity.");
element("page").value = "1";
await click("go-page");
await click("restore-selection");
const pdfRestore = lastLocator("restore-selection");
assert(
  pdfRestore?.data?.matched === true &&
    pdfRestore.data.actual.pageIndex0 === 2 &&
    element("operation-result").dataset.state === "passed" &&
    element("operation-result").textContent.includes(
      "does not restore an exact text highlight"),
  "PDF must visibly restore the selected page while withholding highlight claims.");

element("fixture").value = "epub-horizontal";
await click("open");
FakeEpubReader.instances.at(-1).current = {
  format: "epub",
  readium: {
    href: "EPUB/chapter02.xhtml",
    type: "application/xhtml+xml",
    locations: { fragments: ["p009"], progression: 0.5, position: 9 }
  }
};
const hrefOnlySelection = {
  format: "epub",
  readium: {
    href: "EPUB/chapter02.xhtml",
    type: "application/xhtml+xml",
    text: { highlight: "第2章选中文字" }
  }
};
FakeEpubReader.instances.at(-1).emitSelection(
  "第2章选中文字",
  hrefOnlySelection,
  "selection.locator",
  "href-only");
assert(
  element("selection-state").textContent.includes("第2章选中文字") &&
    element("selection-state").textContent.includes("chapter02.xhtml") &&
    element("selection-state").textContent.includes("href-only") &&
    element("selection-state").textContent.includes("selection.locator"),
  "EPUB selection must be visible with text, href, source and capability.");
stalePdfReader.emitSelection("DELAYED STALE PDF SELECTION");
assert(
  element("selection-state").textContent.includes("第2章选中文字")
    && !element("selection-state").textContent.includes(
      "DELAYED STALE PDF SELECTION"),
  "A callback from an old reader generation must not overwrite the current selection.");
await click("next");
await click("restore-selection");
const epubRestore = lastLocator("restore-selection");
assert(
  epubRestore?.data?.matched === true &&
    epubRestore.data.actual.readium.href === "EPUB/chapter02.xhtml" &&
    epubRestore.data.actual.readium.locations.position === 9 &&
    element("operation-result").dataset.state === "passed" &&
    element("operation-result").textContent.includes("chapter02.xhtml") &&
    element("operation-result").textContent.includes(
      "does not restore an exact text highlight or paragraph"),
  "EPUB must visibly restore the selected locator without claiming highlight restoration.");
assert(
  legacyFullLocatorMatches(
    epubRestore.data.expected,
    epubRestore.data.actual) === false,
  "Preserved red example: the legacy full-locator predicate must reject a real href-only selection.");

await click("open");
const sameFixtureFirst = FakeEpubReader.instances.at(-1);
sameFixtureFirst.emitSelection(
  "FIRST SAME-FIXTURE SELECTION",
  {
    format: "epub",
    readium: {
      href: "EPUB/chapter02.xhtml",
      type: "application/xhtml+xml",
      text: { highlight: "first same-fixture selection" }
    }
  },
  "selection.locator",
  "href-only");
await click("open");
const sameFixtureSecond = FakeEpubReader.instances.at(-1);
assert(
  sameFixtureSecond !== sameFixtureFirst,
  "Opening the same fixture again must create a new reader instance.");
sameFixtureSecond.emitSelection(
  "SECOND SAME-FIXTURE SELECTION",
  {
    format: "epub",
    readium: {
      href: "EPUB/chapter02.xhtml",
      type: "application/xhtml+xml",
      text: { highlight: "second same-fixture selection" }
    }
  },
  "selection.locator",
  "href-only");
sameFixtureFirst.emitSelection(
  "DELAYED OLD SAME-FIXTURE SELECTION",
  {
    format: "epub",
    readium: {
      href: "EPUB/chapter02.xhtml",
      type: "application/xhtml+xml",
      text: { highlight: "delayed old same-fixture selection" }
    }
  },
  "selection.locator",
  "href-only");
assert(
  element("selection-state").textContent.includes(
    "SECOND SAME-FIXTURE SELECTION") &&
    !element("selection-state").textContent.includes(
      "DELAYED OLD SAME-FIXTURE SELECTION"),
  "A delayed callback from the previous instance of the same fixture must not overwrite the current selection.");

console.log(JSON.stringify({
  schema: "tracefold-p1-selection-restore-visible-test",
  schemaVersion: 1,
  passed: true,
  cases: {
    pdfSelectionVisibleWithTextAndPage: true,
    pdfSelectionLocationRestoredWithoutHighlightClaim: true,
    epubSelectionVisibleWithTextAndLocator: true,
    staleReaderCallbackCannotOverwriteSelection: true,
    epubSelectionLocationRestoredWithoutHighlightClaim: true,
    hrefOnlyLegacyFullLocatorPredicateIsRed: true,
    staleSameFixtureReaderCallbackCannotOverwriteSelection: true
  },
  preservedNegative: {
    legacyFullLocatorMatchedHrefOnly: false,
    currentPartialLocatorMatchedHrefOnly: epubRestore.data.matched
  },
  boundaries: {
    exactTextHighlightRestored: false,
    actualWebViewSelection: "NotRun"
  }
}, null, 2));
