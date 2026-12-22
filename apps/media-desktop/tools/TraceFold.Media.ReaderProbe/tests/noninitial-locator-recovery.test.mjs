import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, "../../../../..");
const probePath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/probe.js");
const indexPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/index.html");
const pdfPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/pdf.js");
const epubPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/epub.js");

const config = {
  sessionId: "noninitial-locator-recovery-test",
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
      replaceChildren(...values) { this.children = [...values]; },
      append(value) { this.children.push(value); }
    });
  }
  return elements.get(id);
}

const buttonIds = [
  "open", "close", "previous", "next", "go-page", "capture",
  "restore", "reopen", "observe", "sweep", "negative",
  "bookmark-add", "bookmark-restore", "bookmark-remove",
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
const fetch = async () => ({ json: async () => config });
const performance = {
  now: () => 1,
  memory: undefined,
  getEntriesByType: () => []
};
const context = vm.createContext({
  window,
  document,
  fetch,
  performance,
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
    this.doc = { numPages: 3 };
    FakePdfReader.instances.push(this);
  }
  async open(locator) {
    this.current = locator == null
      ? {
          format: "pdf",
          pageIndex0: 0,
          pageNumber1: 1,
          pageLabel: "i",
          zoom: 1,
          rotation: 0
        }
      : structuredClone(locator);
    this.status("PDF frame loaded — operator visual check pending");
    return { engine: "fake-pdf", pages: 3 };
  }
  async go(locator) {
    if (!Number.isInteger(locator.pageIndex0)
      || locator.pageIndex0 < 0
      || locator.pageIndex0 >= this.doc.numPages) {
      throw new Error("Invalid PDF pageIndex0");
    }
    this.current = {
      ...this.current,
      ...locator,
      pageNumber1: locator.pageIndex0 + 1
    };
  }
  locator() { return structuredClone(this.current); }
  async next() {}
  async setZoom() {}
  async dispose() { this.disposed++; }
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
    this.positions = Array.from({ length: 16 }, (_, index) => index + 1);
    FakeEpubReader.instances.push(this);
  }
  async open(saved) {
    this.current = saved == null
      ? {
          format: "epub",
          readium: {
            href: "EPUB/chapter01.xhtml",
            type: "application/xhtml+xml",
            locations: { fragments: ["p001"], progression: 0, position: 1 }
          }
        }
      : structuredClone(saved);
    this.status("EPUB frame loaded — positions=16");
    return { engine: "fake-epub", positions: this.positions.length };
  }
  async go(saved) {
    if (saved.format !== "epub" || !saved.readium) {
      throw new Error("Invalid EPUB locator");
    }
    this.current = structuredClone(saved);
  }
  async next(delta) {
    const position = this.current.readium.locations.position;
    if (position < 9) {
      this.current.readium = {
        href: "EPUB/chapter02.xhtml",
        type: "application/xhtml+xml",
        locations: { fragments: ["p001"], progression: 0.5, position: 9 }
      };
    } else if (position === 9) {
      this.current.readium = {
        href: "EPUB/chapter02.xhtml",
        type: "application/xhtml+xml",
        locations: { fragments: ["p008"], progression: 0.9375, position: 16 }
      };
    } else {
      this.current.readium = {
        href: "EPUB/chapter01.xhtml",
        type: "application/xhtml+xml",
        locations: { fragments: ["p008"], progression: 1, position: 8 }
      };
    }
    void delta;
  }
  locator() { return structuredClone(this.current); }
  async setZoom() {}
  async dispose() { this.disposed++; }
}

const stubPdf = new vm.SyntheticModule(
  ["PdfReader"],
  function () { this.setExport("PdfReader", FakePdfReader); },
  { context, identifier: "stub-pdf" });
const stubEpub = new vm.SyntheticModule(
  ["EpubReader"],
  function () { this.setExport("EpubReader", FakeEpubReader); },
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
  if (specifier === "/app/pdf.js") return stubPdf;
  if (specifier === "/app/epub.js") return stubEpub;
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
    entry.kind === "locator" && entry.data?.operation === operation).at(-1);
}

function lastReady(state) {
  return sent.filter((entry) =>
    entry.kind === "ready" && entry.data?.state === state).at(-1);
}

element("fixture").value = "pdf-text";
await click("open");
await click("reopen");
assert(
  element("operation-result").dataset.state === "failed"
    && element("operation-result").textContent.includes("No locator captured"),
  "Missing-capture reopen must show explicit capture guidance.");
assert(
  FakePdfReader.instances[0].disposed === 0,
  "Missing-capture reopen must not dispose the active PDF reader.");

element("page").value = "3";
await click("go-page");
await click("capture");
const pdfCapture = lastLocator("capture");
assert(
  pdfCapture?.data?.locator?.pageIndex0 === 2
    && element("capture-state").textContent.includes("pageIndex0=2"),
  "PDF capture must bind the explicit page-3 locator.");

element("fixture").value = "epub-horizontal";
await click("reopen");
assert(
  element("operation-result").textContent.includes(
    "Captured locator belongs to another fixture/version")
    && FakePdfReader.instances[0].disposed === 0,
  "Cross-fixture reopen must reject before disposing the active PDF reader.");

element("fixture").value = "pdf-text";
await click("close");
assert(
  FakePdfReader.instances[0].disposed === 1,
  "Explicit close must dispose the current PDF reader.");
await click("reopen");
const pdfReopen = lastLocator("reopen");
const reopenedPdf = FakePdfReader.instances.at(-1);
assert(
  pdfReopen?.data?.matched === true
    && pdfReopen.data.expected.pageIndex0 === 2
    && pdfReopen.data.actual.pageIndex0 === 2
    && element("operation-result").dataset.state === "passed"
    && element("operation-result").textContent.includes("pageIndex0=2"),
  "PDF destroy-and-reopen must return to page 3 and report expected/actual.");
const pdfResultBeforeFrameStatus = element("operation-result").textContent;
reopenedPdf.status("PDF frame loaded — late renderer status");
assert(
  element("operation-result").textContent === pdfResultBeforeFrameStatus,
  "A later PDF frame status must not overwrite the reopen result.");

element("fixture").value = "epub-horizontal";
await click("open");
await click("next");
await click("next");
await click("capture");
const epubCapture = lastLocator("capture");
assert(
  epubCapture?.data?.locator?.readium?.href === "EPUB/chapter02.xhtml"
    && epubCapture.data.locator.readium.locations.position === 16,
  "EPUB capture must bind the noninitial chapter/anchor/position.");
await click("previous");
const beforeEpubReopen = FakeEpubReader.instances.at(-1).locator();
assert(
  beforeEpubReopen.readium.locations.position !== 16,
  "EPUB test must explicitly leave the captured location before reopening.");
await click("reopen");
const epubReopen = lastLocator("reopen");
const reopenedEpub = FakeEpubReader.instances.at(-1);
assert(
  epubReopen?.data?.matched === true
    && epubReopen.data.actual.readium.href === "EPUB/chapter02.xhtml"
    && epubReopen.data.actual.readium.locations.position === 16
    && element("operation-result").dataset.state === "passed"
    && element("operation-result").textContent.includes("chapter02.xhtml"),
  "EPUB reopen must restore and display the captured chapter/anchor/position.");
const epubResultBeforeFrameStatus = element("operation-result").textContent;
reopenedEpub.status("EPUB frame loaded — positions=16 late status");
assert(
  element("operation-result").textContent === epubResultBeforeFrameStatus,
  "A later EPUB frame status must not overwrite the reopen result.");

const epubDisposedBeforeVersionChange =
  FakeEpubReader.instances.at(-1).disposed;
config.fixtures.find((item) => item.id === "epub-horizontal").version =
  "epub-v2";
await click("reopen");
assert(
  element("operation-result").textContent.includes(
    "Captured locator belongs to another fixture/version")
    && FakeEpubReader.instances.at(-1).disposed
      === epubDisposedBeforeVersionChange,
  "Different-version reopen must remain rejected without destroying the reader.");

const indexSource = fs.readFileSync(indexPath, "utf8");
const pdfSource = fs.readFileSync(pdfPath, "utf8");
const epubSource = fs.readFileSync(epubPath, "utf8");
const staticChecks = {
  captureStateElement: indexSource.includes('id="capture-state"'),
  operationResultElement: indexSource.includes('id="operation-result"'),
  pdfBounds:
    pdfSource.includes("Number.isInteger(locator.pageIndex0)")
    && pdfSource.includes("locator.pageIndex0<0")
    && pdfSource.includes("locator.pageIndex0>=this.doc.numPages"),
  epubSpineAndProgression:
    epubSource.includes("this.spine.has(saved.readium.href)")
    && epubSource.includes("saved.readium.locations?.progression")
    && epubSource.includes("Locator.deserialize(saved.readium)")
};
assert(
  Object.values(staticChecks).every(Boolean),
  "Static UI/engine bindings changed unexpectedly.");

console.log(JSON.stringify({
  schema: "tracefold-p1-noninitial-locator-recovery-test",
  schemaVersion: 1,
  passed: true,
  cases: {
    missingCaptureGuidance: true,
    pdfPageThreeDestroyAndReopen: true,
    epubChapterTwoDestroyAndReopen: true,
    crossFixtureRejectedWithoutDispose: true,
    differentVersionRejectedWithoutDispose: true,
    frameStatusDoesNotOverwriteOperationResult: true
  },
  staticChecks,
  evidence: {
    captureState: element("capture-state").textContent,
    operationResult: element("operation-result").textContent,
    pdfCapture: pdfCapture.data,
    pdfReopen: pdfReopen.data,
    epubCapture: epubCapture.data,
    epubReopen: epubReopen.data,
    finalReady: lastReady("FailedOrUnsupported")?.data ?? null
  }
}, null, 2));
