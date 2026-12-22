import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import {fileURLToPath} from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, "../../../../..");
const probePath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/probe.js",
);
const config = {
  sessionId: "pdf-text-search-visible-test",
  fixtures: [{
    id: "pdf-text",
    type: "pdf",
    version: "a".repeat(64),
    title: "PDF text",
    url: "https://book.test/abcdef0123456789/document.pdf",
  }],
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
      attributes: {},
      className: "",
      children: [],
      onclick: null,
      onchange: null,
      get options() {
        return this.children;
      },
      replaceChildren(...values) {
        this.children = [...values];
      },
      append(...values) {
        this.children.push(...values);
      },
      setAttribute(name, value) {
        this.attributes[name] = value;
      },
    });
  }
  return elements.get(id);
}

const controlIds = [
  "fixture", "open", "close", "previous", "next", "page", "go-page",
  "zoom", "pdf-search-text", "search-pdf-text", "epub-font-size",
  "epub-layout", "apply-epub-preferences", "capture", "restore",
  "restore-selection", "reopen", "observe", "sweep", "negative",
  "bookmark-add", "bookmark-restore", "bookmark-remove",
  "bookmark-reload-shell",
];
const document = {
  getElementById: element,
  createElement(tag) {
    const created = element(`created-${tag}-${elements.size}`);
    created.tag = tag;
    return created;
  },
  querySelectorAll(selector) {
    if (selector !== "button,select,input") return [];
    return controlIds.map(element);
  },
  addEventListener() {},
  removeEventListener() {},
};
const sent = [];
const window = {
  addEventListener() {},
  chrome: {
    webview: {
      postMessage(message) {
        sent.push(structuredClone(message));
      },
    },
  },
};
const context = vm.createContext({
  window,
  document,
  fetch: async () => ({json: async () => config}),
  performance: {
    now: () => 1,
    memory: undefined,
    getEntriesByType: () => [],
  },
  console,
  setTimeout,
  clearTimeout,
});

class FakePdfReader {
  static instances = [];
  constructor(surface, fixture, emit, status) {
    Object.assign(this, {surface, fixture, emit, status});
    this.current = {
      format: "pdf",
      pageIndex0: 0,
      pageNumber1: 1,
      pageLabel: "i",
      zoom: 1,
      rotation: 0,
    };
    this.currentPageText = "PDF page one";
    this.textState = "ExtractableText";
    this.goCalls = [];
    FakePdfReader.instances.push(this);
  }
  async open() {
    return {engine: "fake-pdf", pages: 3};
  }
  async searchText(query) {
    assert.equal(query, "source page 3");
    return {
      query,
      pages: 3,
      textPages: 2,
      noTextPages: 1,
      matchPageCount: 1,
      ocr: false,
      hits: [{
        pageIndex0: 2,
        pageNumber1: 3,
        pageLabel: "1",
        labelOccurrences: 2,
        labelIsUnique: false,
        matchCount: 1,
        snippet: "Offline PDF sample - source page 3",
      }],
    };
  }
  async go(locator) {
    this.goCalls.push(structuredClone(locator));
    this.current = {
      ...this.current,
      pageIndex0: locator.pageIndex0,
      pageNumber1: locator.pageIndex0 + 1,
    };
    this.currentPageText = "Offline PDF sample - source page 3";
  }
  locator() {
    return structuredClone(this.current);
  }
  async next() {}
  async setZoom() {}
  async dispose() {}
}
class FakeEpubReader {}

const pdfStub = new vm.SyntheticModule(
  ["PdfReader"],
  function () {
    this.setExport("PdfReader", FakePdfReader);
  },
  {context, identifier: "stub-pdf"},
);
const epubStub = new vm.SyntheticModule(
  ["EpubReader"],
  function () {
    this.setExport("EpubReader", FakeEpubReader);
  },
  {context, identifier: "stub-epub"},
);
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
  {context, identifier: "stub-bookmarks"},
);
async function loadModule(name) {
  const modulePath = path.join(here, `../web/${name}`);
  const module = new vm.SourceTextModule(fs.readFileSync(modulePath, "utf8"), {
    context,
    identifier: modulePath,
  });
  await module.link(() => {
    throw new Error(`${name} must not import another module.`);
  });
  await module.evaluate();
  return module;
}
const tocModule = await loadModule("toc.js");
const pdfTextIndexModule = await loadModule("pdf-text-index.js");
const probeModule = new vm.SourceTextModule(fs.readFileSync(probePath, "utf8"), {
  context,
  identifier: probePath,
});
await probeModule.link((specifier) => {
  if (specifier === "/app/pdf.js") return pdfStub;
  if (specifier === "/app/epub.js") return epubStub;
  if (specifier === "/app/toc.js") return tocModule;
  if (specifier === "/app/pdf-text-index.js") return pdfTextIndexModule;
  if (specifier === "/app/bookmarks.js") return bookmarksStub;
  throw new Error(`Unexpected probe import: ${specifier}`);
});
await probeModule.evaluate();

element("fixture").value = "pdf-text";
await element("open").onclick();
element("pdf-search-text").value = "source page 3";
await element("search-pdf-text").onclick();

assert.match(element("pdf-search-state").textContent, /1 physical page/);
assert.match(element("pdf-search-state").textContent, /1 page has no extractable text layer/);
assert.match(element("pdf-search-state").textContent, /OCR was not run/);
const result = element("pdf-search-results").children[0];
assert(result, "PDF search result button is missing.");
assert.match(result.attributes["aria-label"], /physical page 3/);
assert.match(result.attributes["aria-label"], /repeats on 2 pages/);
assert.match(result.children[1].textContent, /source page 3/);

await result.onclick();
const reader = FakePdfReader.instances[0];
assert.deepEqual(reader.goCalls, [{pageIndex0: 2}]);
assert.equal(reader.current.pageIndex0, 2);
assert.equal(reader.current.pageNumber1, 3);
assert.match(element("operation-result").textContent, /physical page 3/);
assert.match(element("operation-result").textContent, /rendered PDF text layer/);
const navigation = sent.find((message) =>
  message.kind === "locator"
  && message.data?.operation === "pdf-text-search-navigate");
assert.equal(navigation.data.hit.pageIndex0, 2);
assert.equal(navigation.data.observation.matched, true);
assert.equal(navigation.data.contentState, "ExtractableText");

const stale = result;
await element("close").onclick();
await stale.onclick();
assert.equal(reader.goCalls.length, 1);
assert.match(element("operation-result").textContent, /stale|failed/i);

console.log(JSON.stringify({
  status: "Passed",
  uiSearchResultVisible: true,
  selectedPhysicalPage: reader.current.pageNumber1,
  duplicateLabelDisplayed: true,
  noTextPageExplicit: true,
  staleResultRejectedBeforeNavigation: true,
  actualWebViewVisual: "NotRun",
}));
