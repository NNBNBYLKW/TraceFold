import assert from "node:assert/strict";
import { promises as fs } from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import {
  createPageDraftStore,
  listModifiedPages,
} from "../web/proofread-drafts.js";
import {
  collectPdfTextHighlightRects,
  createPdfTextRangeForItems,
  mapPdfTextSearchHitToItems,
  mapPdfTextSearchHitToItemsUsingUniqueLine,
  normalizeProofreadTextForTextarea,
  resolveProofreadSearchHitSelection,
  searchProofreadPages,
} from "../web/proofread-search.js";
import { createPageRequestGate } from "../web/proofread-state.js";
import { composeProofreadText } from "../web/proofread-copy.js";
import * as proofreadZoom from "../web/proofread-zoom.js";

const here = path.dirname(fileURLToPath(import.meta.url));
const sourcePath = process.env.PROOFREAD_SOURCE_PATH
  ? path.resolve(process.env.PROOFREAD_SOURCE_PATH)
  : path.resolve(here, "../web/proofread.js");
const htmlPath = process.env.PROOFREAD_HTML_PATH
  ? path.resolve(process.env.PROOFREAD_HTML_PATH)
  : path.resolve(here, "../web/proofread.html");
let source = await fs.readFile(sourcePath, "utf8");
const pageHtml = await fs.readFile(htmlPath, "utf8");
source = source.replace(
  'import * as pdfjs from "/vendor/pdfjs/build/pdf.mjs";',
  "const pdfjs = globalThis.__pdfjs;",
).replace(
  'import { createPageRequestGate } from "/app/proofread-state.js";',
  "const { createPageRequestGate } = globalThis.__proofreadState;",
).replace(
  'import {\n  createPageDraftStore,\n  listModifiedPages,\n} from "/app/proofread-drafts.js";',
  "const { createPageDraftStore, listModifiedPages } = globalThis.__proofreadDrafts;",
).replace(
  /import \{\n  collectPdfTextHighlightRects,\n  createPdfTextRangeForItems,\n  mapPdfTextSearchHitToItems,\n  mapPdfTextSearchHitToItemsUsingUniqueLine,\n  normalizeProofreadTextForTextarea,\n  resolveProofreadSearchHitSelection,\n  searchProofreadPages,\n\} from "\/app\/proofread-search\.js";/,
  "const { collectPdfTextHighlightRects, createPdfTextRangeForItems, mapPdfTextSearchHitToItems, mapPdfTextSearchHitToItemsUsingUniqueLine, normalizeProofreadTextForTextarea, resolveProofreadSearchHitSelection, searchProofreadPages } = globalThis.__proofreadSearch;",
).replace(
  'import { composeProofreadText } from "/app/proofread-copy.js";',
  "const { composeProofreadText } = globalThis.__proofreadCopy;",
).replace(
  /import \{\s*DEFAULT_ZOOM_PERCENT,\s*normalizeZoomPercent,\s*planCanvasDimensions,\s*renderScaleForZoom,\s*\} from "\/app\/proofread-zoom\.js";/,
  "const { DEFAULT_ZOOM_PERCENT, normalizeZoomPercent, planCanvasDimensions, renderScaleForZoom } = globalThis.__proofreadZoom;",
);
const controlsStart = pageHtml.indexOf('<section class="controls"');
const controlsEnd = pageHtml.indexOf('</section>', controlsStart);
assert.ok(controlsStart >= 0 && controlsEnd > controlsStart);
const controlsHtml = pageHtml.slice(controlsStart, controlsEnd);
assert.match(controlsHtml, /id="source-state"/);
assert.match(
  controlsHtml,
  /选择新文件只形成“待载入”；确认并核验成功后才切换。/,
);
const hintHtml = pageHtml.match(/<p class="hint">([\s\S]*?)<\/p>/)?.[1] ?? "";
assert.doesNotMatch(hintHtml, /选择新文件只形成/);
const scrollIntoViewCalls = [];
const gateAcceptCalls = [];

class FakeElement {
  constructor(id = "") {
    this.id = id;
    this.files = [];
    this._value = "";
    this.disabled = false;
    this.textContent = "";
    this.dataset = {};
    this.children = [];
    this.className = "";
    this.onclick = null;
    this.onchange = null;
    this.oninput = null;
    this.style = {};
    this.attributes = new Map();
    this.parentElement = null;
    this.firstChild = null;
    this.selectionStart = 0;
    this.selectionEnd = 0;
    this.selectionDirection = "none";
    this.focusCalls = 0;
    this.clientWidth = 320;
    this.clientHeight = 500;
  }
  get value() { return this._value; }
  set value(next) {
    this._value = next;
    if (next === "") this.files = [];
  }
  append(...values) {
    for (const value of values) {
      value.parentElement = this;
    }
    this.children.push(...values);
  }
  replaceChildren(...values) { this.children = [...values]; }
  insertBefore(value, before) {
    const index = before == null
      ? this.children.length
      : this.children.indexOf(before);
    this.children.splice(index < 0 ? this.children.length : index, 0, value);
  }
  add(value, before) {
    if (typeof before === "number") {
      this.children.splice(before, 0, value);
      return;
    }
    this.insertBefore(value, before);
  }
  remove(index) {
    this.children.splice(index, 1);
  }
  setAttribute(name, value) {
    this.attributes.set(name, String(value));
  }
  getAttribute(name) {
    return this.attributes.get(name) ?? null;
  }
  getContext() { return {}; }
  focus() { this.focusCalls += 1; }
  setSelectionRange(start, end, direction = "none") {
    this.selectionStart = start;
    this.selectionEnd = end;
    this.selectionDirection = direction;
  }
  getBoundingClientRect() {
    const width = Number.parseFloat(this.style.width) || 10;
    const height = Number.parseFloat(this.style.height) || 10;
    return {left: 0, top: 0, right: width, bottom: height, width, height};
  }
  scrollIntoView(options) {
    scrollIntoViewCalls.push({element: this, options});
  }
}

const ids = [
  "status", "source-state", "page-state", "result", "page-select", "edited-text",
  "export", "export-all", "copy-all", "copy-state", "pdf-file",
  "extraction-file", "load",
  "shutdown",
  "result-file", "import-result",
  "original-text", "page-meta", "pdf-viewport", "search-query",
  "restore-original", "undo-restore-original",
  "search-button", "search-state", "search-results", "zoom-select",
  "zoom-state", "pdf-location-state", "modified-pages-count",
  "modified-pages-select",
  "modified-pages-jump", "modified-pages-state",
];
const elements = new Map(ids.map((id) => [id, new FakeElement(id)]));
const windowListeners = new Map();
const document = {
  getElementById: (id) => elements.get(id),
  createElement: (tag) => new FakeElement(tag),
  createTextNode: (text) => ({textContent: text, parentElement: null}),
  createRange() {
    return {
      setStart() {},
      setEnd() {},
      getClientRects() {
        return [
          {left: 10, top: 20, right: 42, bottom: 32},
        ];
      },
      detach() {},
    };
  },
};
const deferredA = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredExport = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredBatchExport = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredProofreadPages = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredCopyPages = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredImport = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredPdfExtraction = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredShutdown = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
let createCall = 0;
let exportCall = 0;
let deferNextExport = false;
let deferredExportCalls = 0;
let immediateExportCalls = 0;
let proofreadPagesCall = 0;
let importCall = 0;
let pdfExtractionCall = 0;
let deferNextProofreadPages = false;
let deferNextCopyPages = false;
let failNextProofreadPages = false;
let deferNextImport = false;
let deferNextPdfExtraction = false;
let failNextPageRead = false;
let failNextFirstPageRead = false;
let deferNextFirstPageRead = false;
let pageReadCall = 0;
let pdfPageRequestCall = 0;
let firstPageReadRequested = 0;
let nextCreatedSessionId = null;
let nextSourceIdentity = null;
let deferNextSourceIdentity = false;
let sourceIdentityRequested = 0;
const deferredSourceIdentity = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const deferredFirstPageRead = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
let deferNextActivePageRead = false;
const deferredActivePageRead = (() => {
  let resolve;
  const promise = new Promise((value) => { resolve = value; });
  return { promise, resolve };
})();
const sourceIdentityBySession = new Map();
const uploads = [];
const batchBodies = [];
const importBodies = [];
let batchCall = 0;
let shutdownCall = 0;
let failNextShutdown = false;
let failNextShutdownNetwork = false;
let unexpectedNextShutdown = false;
let deferNextShutdown = false;
let pdfDestroyCall = 0;
let confirmResult = true;
const confirmMessages = [];
let clipboardText = "original clipboard";
let failClipboardWith = null;
const clipboardWrites = [];
const navigator = {
  clipboard: {
    async writeText(text) {
      clipboardWrites.push(text);
      if (failClipboardWith) {
        const error = new Error("clipboard denied");
        error.name = failClipboardWith;
        throw error;
      }
      clipboardText = text;
    },
  },
};
function confirm(message) {
  confirmMessages.push(message);
  return confirmResult;
}
function response(value, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    text: async () => JSON.stringify(value),
    json: async () => value,
  };
}
function sourceIdentity(sessionId) {
  return sourceIdentityBySession.get(sessionId) ?? {
    pdfSha256: "pdf-b",
    extractionSha256: "extraction-b",
    pageOneText: "B source text",
    pageThreeText: "page three text",
  };
}
const fetch = async (url, options = {}) => {
  const pathname = new URL(url, "http://127.0.0.1").pathname;
  if (pathname === "/api/sessions" && options.method === "POST") {
    createCall += 1;
    if (createCall === 1) return deferredA.promise;
    const sessionId = nextCreatedSessionId ?? "session-b";
    nextCreatedSessionId = null;
    return response({status: "created", sessionId}, 201);
  }
  if (pathname.endsWith("/pdf") && options.method === "PUT") {
    uploads.push(pathname);
    return response({status: "stored"}, 201);
  }
  if (pathname.endsWith("/extraction") && options.method === "PUT") {
    uploads.push(pathname);
    return response({status: "stored"}, 201);
  }
  if (pathname.endsWith("/pages")) {
    sourceIdentityRequested += 1;
    if (deferNextSourceIdentity) {
      deferNextSourceIdentity = false;
      await deferredSourceIdentity.promise;
    }
    const sessionId = pathname.split("/")[3];
    const pendingIdentity = nextSourceIdentity ?? {
      pdfSha256: "pdf-b",
      extractionSha256: "extraction-b",
      pageOneText: "B source text",
      pageThreeText: "page three text",
    };
    nextSourceIdentity = null;
    sourceIdentityBySession.set(sessionId, pendingIdentity);
    return response({
      status: "ready",
      sessionId,
      pdfSha256: pendingIdentity.pdfSha256,
      extractionSha256: pendingIdentity.extractionSha256,
      pages: [
        {pageIndex0: 0, pageNumber1: 1, pageLabel: "1", labelOccurrences: 2, textState: "ExtractableText"},
        {pageIndex0: 1, pageNumber1: 2, pageLabel: "2", labelOccurrences: 1, textState: "NoExtractableText"},
        {pageIndex0: 2, pageNumber1: 3, pageLabel: "1", labelOccurrences: 2, textState: "ExtractableText"},
      ],
    });
  }
  if (pathname.endsWith("/extract-text") && options.method === "POST") {
    sourceIdentityRequested += 1;
    if (deferNextSourceIdentity) {
      deferNextSourceIdentity = false;
      await deferredSourceIdentity.promise;
    }
    const sessionId = pathname.split("/")[3];
    pdfExtractionCall += 1;
    if (deferNextPdfExtraction) {
      deferNextPdfExtraction = false;
      return deferredPdfExtraction.promise;
    }
    const pendingIdentity = nextSourceIdentity ?? {
      pdfSha256: "pdf-b",
      extractionSha256: "extraction-b",
      pageOneText: "B source text",
      pageThreeText: "page three text",
    };
    nextSourceIdentity = null;
    sourceIdentityBySession.set(sessionId, pendingIdentity);
    return response({
      status: "ready",
      sessionId,
      pdfBytes: 3,
      pdfSha256: pendingIdentity.pdfSha256,
      extractionBytes: 4,
      extractionSha256: pendingIdentity.extractionSha256,
      extractionGenerated: true,
      generatedExtractionPath:
        `C:\\results\\${sessionId}\\extraction.json`,
      pages: [
        {pageIndex0: 0, pageNumber1: 1, pageLabel: "1", labelOccurrences: 1, textState: "ExtractableText"},
        {pageIndex0: 1, pageNumber1: 2, pageLabel: "2", labelOccurrences: 1, textState: "NoExtractableText"},
        {pageIndex0: 2, pageNumber1: 3, pageLabel: "3", labelOccurrences: 1, textState: "ExtractableText"},
      ],
      summary: {
        pages: 3,
        extractableTextPages: 2,
        noExtractableTextPages: 1,
      },
    });
  }
  if (pathname.endsWith("/proofread-pages")) {
    const sessionId = pathname.split("/")[3];
    const identity = sourceIdentity(sessionId);
    proofreadPagesCall += 1;
    if (failNextProofreadPages) {
      failNextProofreadPages = false;
      return response({
        code: "synthetic_corpus_failure",
        message: "synthetic corpus failure",
      }, 500);
    }
    const value = response({
      status: "ready",
      sessionId,
      pdfSha256: identity.pdfSha256,
      extractionSha256: identity.extractionSha256,
      pages: [
        {
          pageIndex0: 0,
          pageNumber1: 1,
          pageLabel: "1",
          labelOccurrences: 2,
          textState: "ExtractableText",
          text: identity.pageOneText,
        },
        {
          pageIndex0: 1,
          pageNumber1: 2,
          pageLabel: "2",
          labelOccurrences: 1,
          textState: "NoExtractableText",
          text: "ghost-only image text",
        },
        {
          pageIndex0: 2,
          pageNumber1: 3,
          pageLabel: "1",
          labelOccurrences: 2,
          textState: "ExtractableText",
          text: identity.pageThreeText,
        },
      ],
    });
    if (deferNextCopyPages) {
      deferNextCopyPages = false;
      return deferredCopyPages.promise;
    }
    if (deferNextProofreadPages) {
      deferNextProofreadPages = false;
      return deferredProofreadPages.promise;
    }
    return value;
  }
  if (pathname.endsWith("/page/1")) {
    const sessionId = pathname.split("/")[3];
    const identity = sourceIdentity(sessionId);
    pageReadCall += 1;
    firstPageReadRequested += 1;
    if (failNextFirstPageRead) {
      failNextFirstPageRead = false;
      return response({
        code: "synthetic_first_page_failure",
        message: "synthetic first page failure",
      }, 500);
    }
    if (deferNextFirstPageRead) {
      deferNextFirstPageRead = false;
      await deferredFirstPageRead.promise;
    }
    if (failNextPageRead) {
      failNextPageRead = false;
      throw new Error("synthetic page refresh failure");
    }
    return response({
      status: "page",
      pageIndex0: 0,
      pageNumber1: 1,
      pageLabel: "1",
      labelOccurrences: 2,
      textState: "ExtractableText",
      text: identity.pageOneText,
    });
  }
  if (pathname.endsWith("/page/2")) {
    pageReadCall += 1;
    return response({
      status: "page",
      pageIndex0: 1,
      pageNumber1: 2,
      pageLabel: "2",
      labelOccurrences: 1,
      textState: "NoExtractableText",
      text: "",
    });
  }
  if (pathname.endsWith("/page/3")) {
    const sessionId = pathname.split("/")[3];
    const identity = sourceIdentity(sessionId);
    pageReadCall += 1;
    if (deferNextActivePageRead) {
      deferNextActivePageRead = false;
      await deferredActivePageRead.promise;
    }
    return response({
      status: "page",
      pageIndex0: 2,
      pageNumber1: 3,
      pageLabel: "1",
      labelOccurrences: 2,
      textState: "ExtractableText",
      text: identity.pageThreeText,
    });
  }
  if (pathname.endsWith("/export") && options.method === "POST") {
    exportCall += 1;
    if (deferNextExport) {
      deferNextExport = false;
      deferredExportCalls += 1;
      return deferredExport.promise;
    }
    immediateExportCalls += 1;
    const body = JSON.parse(options.body);
    return response({
      status: "exported",
      pageNumber1: body.pageNumber1,
      pageIndex0: body.pageNumber1 - 1,
      outputPath: `proofread-page-${body.pageNumber1}.json`,
      downloadUrl:
        `/api/sessions/${pathname.split("/")[3]}/results/proofread-page-${body.pageNumber1}.json`,
    });
  }
  if (pathname.endsWith("/export-batch") && options.method === "POST") {
    const sessionId = pathname.split("/")[3];
    batchCall += 1;
    const body = JSON.parse(options.body);
    batchBodies.push(body);
    if (batchCall === 1) return deferredBatchExport.promise;
    return response({
      status: "exported",
      correctedPages: body.pages.map((page) => ({
        pageNumber1: page.pageNumber1,
        pageIndex0: page.pageNumber1 - 1,
      })),
      outputPath: "proofread-batch-2.json",
      downloadUrl:
        `/api/sessions/${sessionId}/results/proofread-batch-2.json`,
    });
  }
  if (pathname.endsWith("/import-result") && options.method === "PUT") {
    const sessionId = pathname.split("/")[3];
    importCall += 1;
    importBodies.push(JSON.parse(new TextDecoder().decode(options.body)));
    if (deferNextImport) {
      deferNextImport = false;
      return deferredImport.promise;
    }
    return response({
      status: "imported",
      sessionId,
      importedDrafts: importCall === 1
        ? [{pageNumber1: 3, text: "imported old page three"}]
        : [{pageNumber1: 1, text: "replacement import page one"}],
      appliedPageNumbers: importCall === 1 ? [3] : [1, 2],
      noOpPageNumbers: importCall === 1 ? [] : [2],
      rawCorrectionsBytesVerified: false,
    });
  }
  if (pathname === "/api/shutdown" && options.method === "POST") {
    shutdownCall += 1;
    if (failNextShutdownNetwork) {
      failNextShutdownNetwork = false;
      throw new Error("synthetic shutdown network failure");
    }
    if (deferNextShutdown) {
      deferNextShutdown = false;
      return deferredShutdown.promise;
    }
    if (failNextShutdown) {
      failNextShutdown = false;
      return response({
        code: "synthetic_shutdown_failure",
        message: "synthetic shutdown failure",
      }, 503);
    }
    if (unexpectedNextShutdown) {
      unexpectedNextShutdown = false;
      return response({status: "stopped"});
    }
    return response({status: "stopping"});
  }
  throw new Error(`Unexpected fetch: ${options.method ?? "GET"} ${pathname}`);
};
const pdfPage = {
  getViewport: ({scale}) => ({
    width: 100 * scale * pdfViewportUserUnit,
    height: 80 * scale * pdfViewportUserUnit,
    scale,
    userUnit: pdfViewportUserUnit,
    rotation: pdfViewportRotation,
    rawDims: {
      pageWidth: 100,
      pageHeight: 80,
      pageX: 0,
      pageY: 0,
    },
  }),
  render: () => ({promise: Promise.resolve(), cancel() {}}),
  getTextContent: async () => ({
    items: [{
      str: elements.get("original-text").value,
      hasEOL: false,
      transform: [1, 0, 0, 1, 10, 20],
      width: 90,
      height: 12,
      fontName: "sans-serif",
      dir: "ltr",
    }],
    styles: {
      "sans-serif": {
        fontFamily: "sans-serif",
        ascent: 0.8,
        descent: -0.2,
        vertical: false,
      },
    },
    lang: "en",
  }),
};
class FakeTextLayer {
  constructor({textContentSource, container, viewport}) {
    this.viewport = viewport;
    container.setAttribute(
      "data-main-rotation",
      String(viewport.rotation),
    );
    this.textDivs = [];
    this.textContentItemsStr = [];
    for (const item of textContentSource.items) {
      const span = document.createElement("span");
      span.textContent = item.str;
      span.firstChild = document.createTextNode(item.str);
      span.firstChild.parentElement = span;
      container.append(span);
      this.textDivs.push(span);
      this.textContentItemsStr.push(item.str);
    }
  }
  async render() {
    if (FakeTextLayer.failNextRender) {
      FakeTextLayer.failNextRender = false;
      throw new Error("synthetic text layer failure");
    }
    FakeTextLayer.lastViewport = this.viewport;
  }
}
FakeTextLayer.failNextRender = false;
FakeTextLayer.lastViewport = null;
let pdfViewportUserUnit = 1;
let pdfViewportRotation = 0;
const pdfjs = {
  GlobalWorkerOptions: {},
  TextLayer: FakeTextLayer,
  getDocument: () => ({
    promise: Promise.resolve({
      getPage: async (pageNumber1) => {
        pdfPageRequestCall += 1;
        return {...pdfPage, pageNumber1};
      },
      destroy: async () => { pdfDestroyCall += 1; },
    }),
  }),
};
function createObservedPageRequestGate() {
  const gate = createPageRequestGate();
  return {
    ...gate,
    begin(sessionId, pageNumber1) {
      return gate.begin(sessionId, pageNumber1);
    },
    clear() {
      gate.clear();
    },
    accepts(request, sessionId, pageNumber1) {
      const accepted = gate.accepts(request, sessionId, pageNumber1);
      gateAcceptCalls.push({
        request,
        sessionId,
        pageNumber1,
        accepted,
      });
      return accepted;
    },
  };
}
const context = vm.createContext({
  __pdfjs: pdfjs,
  __proofreadState: {createPageRequestGate: createObservedPageRequestGate},
  __proofreadDrafts: {createPageDraftStore, listModifiedPages},
  __proofreadSearch: {
    collectPdfTextHighlightRects,
    createPdfTextRangeForItems,
    mapPdfTextSearchHitToItems,
    mapPdfTextSearchHitToItemsUsingUniqueLine,
    normalizeProofreadTextForTextarea,
    resolveProofreadSearchHitSelection,
    searchProofreadPages,
  },
  __proofreadCopy: {composeProofreadText},
  __proofreadZoom: proofreadZoom,
  document,
  navigator,
  window: {devicePixelRatio: 1},
  fetch,
  confirm,
  TextDecoder,
  TextEncoder,
  addEventListener: (name, listener) => windowListeners.set(name, listener),
  removeEventListener: (name, listener) => {
    if (windowListeners.get(name) === listener) {
      windowListeners.delete(name);
    }
  },
  console,
  setTimeout,
  clearTimeout,
});
const module = new vm.SourceTextModule(source, {context, identifier: sourcePath});
await module.link(() => { throw new Error("Unexpected module dependency"); });
await module.evaluate();
assert.doesNotMatch(
  source,
  /\$\("(?:pdf|extraction)-file"\)\.value\s*=/,
);
assert.equal(elements.get("copy-all").disabled, true);
assert.equal(elements.get("restore-original").disabled, true);
assert.equal(elements.get("undo-restore-original").hidden, true);

async function settleUntil(predicate) {
  for (let attempt = 0; attempt < 20; attempt += 1) {
    await Promise.resolve();
    await new Promise((resolve) => setImmediate(resolve));
    if (predicate()) return;
  }
  throw new Error("DOM state did not settle.");
}

const pdfA = {
  name: "source-a.pdf",
  size: 1,
  lastModified: 1,
  arrayBuffer: async () => new Uint8Array([1]).buffer,
};
const jsonA = {
  name: "source-a.json",
  size: 1,
  lastModified: 1,
  arrayBuffer: async () => new Uint8Array([2]).buffer,
};
const pdfB = {
  name: "source-b.pdf",
  size: 1,
  lastModified: 2,
  arrayBuffer: async () => new Uint8Array([3]).buffer,
};
const jsonB = {
  name: "source-b.json",
  size: 1,
  lastModified: 2,
  arrayBuffer: async () => new Uint8Array([4]).buffer,
};
const pdfC = {
  name: "source-c.pdf",
  size: 1,
  lastModified: 3,
  arrayBuffer: async () => new Uint8Array([5]).buffer,
};
const jsonC = {
  name: "source-c.json",
  size: 1,
  lastModified: 3,
  arrayBuffer: async () => new Uint8Array([6]).buffer,
};
const pdfD = {
  name: "source-d.pdf",
  size: 1,
  lastModified: 4,
  arrayBuffer: async () => new Uint8Array([7]).buffer,
};
const jsonD = {
  name: "source-d.json",
  size: 1,
  lastModified: 4,
  arrayBuffer: async () => new Uint8Array([8]).buffer,
};

elements.get("pdf-file").files = [pdfA];
elements.get("extraction-file").files = [jsonA];
const firstLoad = elements.get("load").onclick();
await Promise.resolve();
elements.get("pdf-file").files = [pdfB];
elements.get("extraction-file").files = [jsonB];
const secondLoad = elements.get("load").onclick();
await secondLoad;
assert.match(elements.get("status").textContent, /来源身份已核验/);
assert.equal(elements.get("original-text").value, "B source text");
assert.equal(elements.get("edited-text").value, "B source text");
assert.equal(elements.get("page-select").disabled, false);
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：0 页");
assert.equal(elements.get("modified-pages-select").children.length, 0);
assert.equal(elements.get("modified-pages-jump").disabled, true);
assert.match(elements.get("modified-pages-state").textContent, /没有已修改物理页/);
await settleUntil(() =>
  elements.get("copy-all").disabled === false
  && elements.get("copy-state").dataset.state === "passed");
assert.equal(proofreadPagesCall, 1);

// Membership changes update only the affected option. Typing within one
// already-modified page must not rebuild options or steal select focus/value.
elements.get("edited-text").value = "typed page one 0";
elements.get("edited-text").oninput();
const stableModifiedOption =
  elements.get("modified-pages-select").children[0];
elements.get("modified-pages-select").value = "1";
for (let index = 1; index <= 20; index += 1) {
  elements.get("edited-text").value = `typed page one ${index}`;
  elements.get("edited-text").oninput();
}
assert.equal(
  elements.get("modified-pages-select").children[0],
  stableModifiedOption,
);
assert.equal(elements.get("modified-pages-select").value, "1");
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
elements.get("edited-text").value = "B source text";
elements.get("edited-text").oninput();
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：0 页");
assert.equal(elements.get("modified-pages-select").children.length, 0);

// A prior result can be imported into a source session; importing same-text
// correction records is reported but does not become a draft.
const priorResultFile = {
  name: "prior-proofread.json",
  arrayBuffer: async () => new TextEncoder().encode(
    JSON.stringify({schema: "tracefold.pdf-text-proofread.result"}),
  ).buffer,
};
elements.get("result-file").files = [priorResultFile];
elements.get("result-file").onchange();
assert.equal(elements.get("import-result").disabled, false);
await elements.get("import-result").onclick();
assert.equal(importCall, 1);
assert.equal(confirmMessages.length, 0);
assert.match(elements.get("status").textContent, /恢复 1 个实际修改页/);
assert.match(elements.get("result").textContent, /未提供原 corrections 文件/);
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
assert.equal(elements.get("modified-pages-select").children.length, 1);
assert.equal(elements.get("modified-pages-select").children[0].value, "3");
assert.match(
  elements.get("modified-pages-select").children[0].textContent,
  /物理第 3 页/,
);
elements.get("modified-pages-select").value = "3";
await elements.get("modified-pages-jump").onclick();
assert.equal(elements.get("edited-text").value, "imported old page three");
assert.match(elements.get("modified-pages-state").textContent, /已返回物理第 3 页/);
const pageReadsAfterModifiedJump = pageReadCall;
await elements.get("modified-pages-jump").onclick();
assert.equal(pageReadCall, pageReadsAfterModifiedJump);
assert.match(elements.get("modified-pages-state").textContent, /当前已在物理第 3 页/);
elements.get("edited-text").value = "updated old page three";
elements.get("edited-text").oninput();
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
elements.get("edited-text").value = "imported old page three";
elements.get("edited-text").oninput();
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, "B source text");
elements.get("edited-text").value = "temporary B page one draft";
elements.get("edited-text").oninput();
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：2 页");
assert.deepEqual(
  elements.get("modified-pages-select").children.map((option) => option.value),
  ["1", "3"],
);
deferNextActivePageRead = true;
elements.get("modified-pages-select").value = "3";
const staleModifiedJump = elements.get("modified-pages-jump").onclick();
for (let index = 0; index < 20 && deferNextActivePageRead; index += 1) {
  await Promise.resolve();
}
assert.equal(deferNextActivePageRead, false);
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
deferredActivePageRead.resolve();
await staleModifiedJump;
assert.equal(elements.get("page-select").value, "1");
assert.equal(elements.get("edited-text").value, "temporary B page one draft");
assert.doesNotMatch(
  elements.get("modified-pages-state").textContent,
  /已返回物理第 3 页/,
);
elements.get("edited-text").value = "B source text";
elements.get("edited-text").oninput();
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
assert.deepEqual(
  elements.get("modified-pages-select").children.map((option) => option.value),
  ["3"],
);

// Copy uses the same identity-bound corpus as search, overlays the current
// unexported page and restored prior-result drafts, and follows physical order
// without page labels or non-extractable text.
assert.equal(clipboardWrites.length, 0);
const pageOneCopyDraft = "current page one copy";
elements.get("edited-text").value = pageOneCopyDraft;
elements.get("edited-text").oninput();
const firstCopy = elements.get("copy-all").onclick();
assert.equal(clipboardWrites.length, 1);
assert.equal(proofreadPagesCall, 1);
await firstCopy;
assert.deepEqual(clipboardWrites, [
  `${pageOneCopyDraft}\n\nimported old page three`,
]);
assert.equal(
  clipboardText,
  `${pageOneCopyDraft}\n\nimported old page three`,
);
assert.match(elements.get("result").textContent, /已复制 2 个可文本物理页/);
assert.doesNotMatch(clipboardText, /物理第|页标签|ghost-only/);
assert.equal(elements.get("edited-text").value, pageOneCopyDraft);

// A denied clipboard write reports failure and leaves both the draft and the
// prior clipboard content untouched.
clipboardText = "clipboard before denied write";
failClipboardWith = "NotAllowedError";
elements.get("edited-text").value = "draft survives denied clipboard";
elements.get("edited-text").oninput();
const deniedCopy = elements.get("copy-all").onclick();
assert.equal(clipboardWrites.length, 2);
await deniedCopy;
assert.equal(clipboardText, "clipboard before denied write");
assert.match(elements.get("result").textContent, /未授权剪贴板写入/);
assert.equal(
  elements.get("edited-text").value,
  "draft survives denied clipboard",
);
failClipboardWith = null;

// Clearing the active page is authoritative: copy must not fall back to the
// extracted text for that physical page.
clipboardText = "before active delete";
elements.get("edited-text").value = "";
elements.get("edited-text").oninput();
await elements.get("copy-all").onclick();
assert.equal(clipboardText, "imported old page three");
assert.match(elements.get("result").textContent, /已复制 1 个可文本物理页/);
elements.get("edited-text").value = "B source text";
elements.get("edited-text").oninput();

elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
elements.get("edited-text").value = "page three text";
elements.get("edited-text").oninput();
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();

// A completed export from the old page must not leak its text or re-enable
// the editor while the newly selected page is still loading.
elements.get("edited-text").value = "old page one text";
deferNextExport = true;
const oldExport = elements.get("export").onclick();
assert.equal(elements.get("export-all").disabled, true);
await elements.get("export-all").onclick();
assert.equal(batchBodies.length, 0);
elements.get("page-select").value = "3";
const pageChange = elements.get("page-select").onchange();
await pageChange;
assert.equal(elements.get("edited-text").value, "page three text");
assert.equal(elements.get("original-text").value, "page three text");
deferredExport.resolve(response({
  status: "exported",
  pageNumber1: 1,
  pageIndex0: 0,
  outputPath: "proofread-old.json",
  downloadUrl: "/api/sessions/session-b/results/proofread-old.json",
}));
await oldExport;
assert.equal(elements.get("edited-text").value, "page three text");
assert.doesNotMatch(elements.get("result").textContent, /old page one text/);

// A batch save snapshots changed physical pages, then survives a rapid page
// switch without replacing the newly displayed page text.
elements.get("edited-text").value = "batch page three";
elements.get("edited-text").oninput();
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
elements.get("edited-text").value = "batch page one";
elements.get("edited-text").oninput();
const batchExport = elements.get("export-all").onclick();
assert.equal(elements.get("export-all").disabled, true);
assert.equal(elements.get("export").disabled, true);
await elements.get("export").onclick();
assert.equal(exportCall, 1);
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, "batch page three");
assert.equal(elements.get("export").disabled, true);
deferredBatchExport.resolve(response({
  status: "exported",
  correctedPages: [
    {pageNumber1: 1, pageIndex0: 0},
    {pageNumber1: 3, pageIndex0: 2},
  ],
  outputPath: "proofread-batch.json",
  downloadUrl: "/api/sessions/session-b/results/proofread-batch.json",
}));
await batchExport;
assert.deepEqual(batchBodies[0].pages, [
  {pageNumber1: 1, text: "batch page one"},
  {pageNumber1: 3, text: "batch page three"},
]);
assert.equal(elements.get("edited-text").value, "batch page three");
assert.equal(
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("2 个已修改物理页"),
  ),
  true,
);
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：2 页");
assert.deepEqual(
  elements.get("modified-pages-select").children.map((option) => option.value),
  ["1", "3"],
);
assert.equal(elements.get("export-all").disabled, false);

// Replacing existing drafts requires an explicit confirmation; cancelling
// leaves both the draft and the displayed text untouched.
confirmResult = false;
const importCallsBeforeCancel = importCall;
await elements.get("import-result").onclick();
assert.equal(importCall, importCallsBeforeCancel);
assert.equal(confirmMessages.length, 1);
assert.match(confirmMessages[0], /当前会话有 2 页校对内容/);
assert.match(confirmMessages[0], /导入旧校对稿将更新这些页/);
assert.doesNotMatch(confirmMessages[0], /未导出/);
assert.equal(elements.get("edited-text").value, "batch page three");
assert.match(elements.get("status").textContent, /当前草稿保持不变/);
const uploadsBeforeSecondLoad = uploads.length;
await elements.get("load").onclick();
assert.equal(uploads.length, uploadsBeforeSecondLoad);
assert.equal(elements.get("edited-text").value, "batch page three");
assert.match(elements.get("status").textContent, /当前来源已经载入/);

deferredA.resolve(response({status: "error", code: "late", message: "A failed late"}, 500));
await firstLoad;
assert.match(elements.get("status").textContent, /当前来源已经载入/);
assert.doesNotMatch(elements.get("status").textContent, /A failed late/);
assert.equal(elements.get("original-text").value, "page three text");
assert.equal(elements.get("edited-text").value, "batch page three");
assert.equal(uploads.filter((value) => value.includes("session-b")).length, 2);

// Leaving a non-extractable page must not add a draft or request payload entry.
elements.get("page-select").value = "2";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").disabled, true);
await elements.get("export-all").onclick();
assert.deepEqual(batchBodies[1].pages, [
  {pageNumber1: 1, text: "batch page one"},
  {pageNumber1: 3, text: "batch page three"},
]);

// Search uses the current unexported draft, distinguishes duplicate page
// labels by physical page number, and opens only the requested page.
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
const draftSearchText = `${elements.get("edited-text").value}\n查找草稿唯一词`;
elements.get("edited-text").value = draftSearchText;
elements.get("edited-text").oninput();
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
const uploadsBeforeSearch = uploads.length;
const exportsBeforeSearch = exportCall + batchCall;
elements.get("search-query").value = "查找草稿唯一词";
await elements.get("search-button").onclick();
assert.equal(proofreadPagesCall, 1);
assert.equal(elements.get("search-results").children.length, 1);
const draftHitButton = elements.get("search-results").children[0].children[0];
assert.match(draftHitButton.textContent, /物理第 3 页/);
assert.match(draftHitButton.textContent, /重复标签/);
await draftHitButton.onclick();
assert.equal(elements.get("page-select").value, "3");
assert.equal(elements.get("original-text").value, "page three text");
assert.equal(elements.get("edited-text").value, draftSearchText);
assert.equal(
  elements.get("edited-text").selectionStart,
  draftSearchText.indexOf("查找草稿唯一词"),
);
assert.equal(
  elements.get("edited-text").selectionEnd,
  draftSearchText.indexOf("查找草稿唯一词") + "查找草稿唯一词".length,
);
assert.match(elements.get("search-state").textContent, /当前未导出草稿/);
assert.equal(uploads.length, uploadsBeforeSearch);
assert.equal(exportCall + batchCall, exportsBeforeSearch);

// Repeated terms on one loaded page select the exact activated occurrence
// without clearing the canvas, refetching the page or rebuilding the text.
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
const repeatedText = "前缀😀 选中词 中间 选中词 结尾";
const repeatedTerm = "选中词";
elements.get("edited-text").value = repeatedText;
elements.get("edited-text").oninput();
elements.get("search-query").value = repeatedTerm;
await elements.get("search-button").onclick();
assert.equal(elements.get("search-results").children.length, 2);
const pageReadsBeforeSelection = pageReadCall;
const pdfPageRequestsBeforeSelection = pdfPageRequestCall;
const originalBeforeSelection = elements.get("original-text").value;
const focusCallsBeforeSelection = elements.get("edited-text").focusCalls;
await elements.get("search-results").children[1].children[0].onclick();
assert.equal(
  elements.get("edited-text").selectionStart,
  repeatedText.lastIndexOf(repeatedTerm),
);
assert.equal(
  elements.get("edited-text").selectionEnd,
  repeatedText.lastIndexOf(repeatedTerm) + repeatedTerm.length,
);
assert.equal(
  elements.get("edited-text").selectionDirection,
  "forward",
);
assert.equal(
  elements.get("edited-text").focusCalls,
  focusCallsBeforeSelection + 1,
);
assert.equal(pageReadCall, pageReadsBeforeSelection);
assert.equal(pdfPageRequestCall, pdfPageRequestsBeforeSelection);
assert.equal(elements.get("original-text").value, originalBeforeSelection);
assert.equal(elements.get("edited-text").value, repeatedText);
assert.match(elements.get("search-state").textContent, /校正文稿中选中/);

// The original-page action is explicit and conservatively refuses a page
// whose current proofread draft differs from the verified extraction.
const modifiedOriginalPageButton =
  elements.get("search-results").children[1].children[1];
await modifiedOriginalPageButton.onclick();
assert.match(
  elements.get("pdf-location-state").textContent,
  /整行在原始提取文本中不存在/,
);

// If the loaded value no longer contains the recorded exact text, a late
// click must not move focus or alter the selection.
const repeatedButton = elements.get("search-results").children[1].children[0];
elements.get("edited-text").value =
  repeatedText.replace("选中词 结尾", "其他 结尾");
elements.get("edited-text").setSelectionRange(3, 3);
const failedSelectionFocus = elements.get("edited-text").focusCalls;
await repeatedButton.onclick();
assert.equal(elements.get("edited-text").selectionStart, 3);
assert.equal(elements.get("edited-text").selectionEnd, 3);
assert.equal(elements.get("edited-text").focusCalls, failedSelectionFocus);
assert.match(elements.get("search-state").textContent, /未移动校正文稿光标/);
elements.get("edited-text").value = repeatedText;

// A changed page can still map a hit whose complete physical line is
// unchanged and unique in both the current draft and verified extraction.
const unchangedOriginalLineDraft =
  "A changed title with another length\npage one text";
elements.get("edited-text").value = unchangedOriginalLineDraft;
elements.get("edited-text").oninput();
elements.get("search-query").value = "one";
await elements.get("search-button").onclick();
assert.equal(elements.get("search-results").children.length, 1);
await elements
  .get("search-results")
  .children[0]
  .children[1]
  .onclick();
const uniqueLineOriginalPageButton =
  elements.get("search-results").children[0].children[1];
assert.match(
  elements.get("pdf-location-state").textContent,
  /对应原文唯一整行/,
);
assert.ok(
  elements.get("pdf-viewport").children[0].children.some(
    (child) => child.className === "pdfProofreadHighlightLayer",
  ),
);
elements.get("edited-text").value =
  "A newer changed title\npage one text";
elements.get("edited-text").oninput();
await uniqueLineOriginalPageButton.onclick();
assert.match(
  elements.get("pdf-location-state").textContent,
  /已清除/,
);
assert.equal(
  elements.get("pdf-viewport").children[0].children.some(
    (child) => child.className === "pdfProofreadHighlightLayer",
  ),
  false,
);

// When the display is capped, the summary must distinguish displayed rows
// from the complete hit count.
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
const manyHitsDraft = Array.from({length: 105}, () => "capword").join(" ");
elements.get("edited-text").value = manyHitsDraft;
elements.get("edited-text").oninput();
elements.get("search-query").value = "capword";
await elements.get("search-button").onclick();
assert.equal(elements.get("search-results").children.length, 100);
assert.match(elements.get("search-state").textContent, /共找到 105 个命中/);
assert.match(elements.get("search-state").textContent, /当前显示前 100 条/);

// A stale result button reference must not navigate after the draft changed.
elements.get("search-query").value = "查找草稿唯一词";
elements.get("search-query").oninput();
await elements.get("search-button").onclick();
assert.equal(elements.get("search-results").children.length, 1);
const staleHitButton = elements.get("search-results").children[0].children[0];
const pageReadsBeforeStaleClick = pageReadCall;
elements.get("edited-text").value = "current page one edit";
elements.get("edited-text").oninput();
elements.get("edited-text").setSelectionRange(2, 5);
const staleFocusCalls = elements.get("edited-text").focusCalls;
await staleHitButton.onclick();
assert.equal(elements.get("page-select").value, "1");
assert.equal(pageReadCall, pageReadsBeforeStaleClick);
assert.equal(elements.get("edited-text").selectionStart, 2);
assert.equal(elements.get("edited-text").selectionEnd, 5);
assert.equal(elements.get("edited-text").focusCalls, staleFocusCalls);

// Reverting a page to its extracted text removes the draft from search.
pdfViewportUserUnit = 2;
pdfViewportRotation = 90;
FakeTextLayer.lastViewport = null;
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
elements.get("edited-text").value = "page three text";
elements.get("edited-text").oninput();
await elements.get("search-button").onclick();
assert.equal(elements.get("search-results").children.length, 0);
assert.match(elements.get("search-state").textContent, /找到 0 个命中/);

// An unmodified extracted page maps the exact hit into the frozen PDF.js
// text layer and paints only rectangles derived from that text-node range.
elements.get("search-query").value = "three";
await elements.get("search-button").onclick();
assert.equal(elements.get("search-results").children.length, 1);
FakeTextLayer.failNextRender = true;
const originalPageButton =
  elements.get("search-results").children[0].children[1];
await originalPageButton.onclick();
assert.equal(
  elements.get("pdf-viewport").children[0].children.some(
    (child) => child.className === "textLayer pdfProofreadTextLayer",
  ),
  false,
);
assert.match(elements.get("pdf-location-state").textContent, /失败/);
await originalPageButton.onclick();
assert.match(elements.get("pdf-location-state").textContent, /真实文本节点/);
const renderedPage = elements.get("pdf-viewport").children[0];
assert.equal(renderedPage.className, "pdfProofreadPage");
assert.equal(renderedPage.style["--scale-factor"], "1.2");
assert.equal(renderedPage.style["--user-unit"], "2");
assert.equal(FakeTextLayer.lastViewport.scale, 1.2);
assert.equal(FakeTextLayer.lastViewport.userUnit, 2);
assert.equal(FakeTextLayer.lastViewport.rotation, 90);
const textLayer = renderedPage.children.find(
  (child) => child.className === "textLayer pdfProofreadTextLayer",
);
assert.ok(textLayer);
assert.equal(textLayer.getAttribute("aria-hidden"), "true");
assert.equal(textLayer.getAttribute("data-main-rotation"), "90");
const highlightLayer = renderedPage.children.find(
  (child) => child.className === "pdfProofreadHighlightLayer",
);
assert.ok(highlightLayer);
assert.equal(highlightLayer.children.length, 1);
assert.equal(highlightLayer.children[0].style.width, "32px");
assert.equal(
  scrollIntoViewCalls.at(-1).element,
  highlightLayer.children[0],
);
assert.equal(scrollIntoViewCalls.at(-1).options.block, "center");
assert.equal(scrollIntoViewCalls.at(-1).options.inline, "center");

elements.get("zoom-select").value = "150";
await elements.get("zoom-select").onchange();
const zoomedPage = elements.get("pdf-viewport").children[0];
assert.notEqual(zoomedPage, renderedPage);
assert.equal(zoomedPage.style["--scale-factor"], "1.8");
const zoomedHighlight = zoomedPage.children.find(
  (child) => child.className === "pdfProofreadHighlightLayer",
);
assert.ok(zoomedHighlight);
assert.equal(zoomedHighlight.children.length, 1);
assert.equal(
  scrollIntoViewCalls.at(-1).element,
  zoomedHighlight.children[0],
);
assert.match(elements.get("pdf-location-state").textContent, /真实文本节点/);

elements.get("page-select").value = "2";
await elements.get("page-select").onchange();
assert.equal(
  elements.get("pdf-viewport").children[0].children.some(
    (child) => child.className === "pdfProofreadHighlightLayer",
  ),
  false,
);
assert.match(elements.get("pdf-location-state").textContent, /没有可映射/);
assert.equal(elements.get("restore-original").disabled, true);
assert.equal(elements.get("undo-restore-original").hidden, true);
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(elements.get("original-text").value, "page three text");

// Search never invents text on an image-only physical page.
elements.get("search-query").value = "ghost-only";
elements.get("search-query").oninput();
await elements.get("search-button").onclick();
assert.equal(elements.get("search-results").children.length, 0);
assert.match(elements.get("search-state").textContent, /物理第 2 页无可提取/);

// Clearing the query immediately clears the prior presentation.
elements.get("search-query").value = "";
elements.get("search-query").oninput();
assert.equal(elements.get("search-results").children.length, 0);
assert.match(elements.get("search-state").textContent, /关键词已改变/);

// Confirming replacement imports only the prior result's actual changed
// pages. A same-text correction is reported separately and does not become a
// draft.
confirmResult = true;
await elements.get("import-result").onclick();
assert.equal(importCall, 2);
assert.equal(confirmMessages.length, 2);
assert.match(elements.get("status").textContent, /恢复 1 个实际修改页/);
assert.match(elements.get("result").textContent, /1 个与提取原文相同/);
assert.equal(elements.get("edited-text").value, "page three text");
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, "replacement import page one");
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
assert.deepEqual(
  elements.get("modified-pages-select").children.map((option) => option.value),
  ["1"],
);

// Once replacement has committed, a later page-refresh failure is reported as
// applied-with-refresh-failed, not as though the drafts were not imported.
failNextPageRead = true;
await elements.get("import-result").onclick();
assert.match(elements.get("status").textContent, /已导入并保留草稿/);
assert.match(elements.get("status").textContent, /刷新失败/);
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, "replacement import page one");

// Selecting a replacement only creates a pending source. It must not clear the
// active session, its selected page, or the existing proofreading content.
const uploadsBeforePendingSelection = uploads.length;
elements.get("pdf-file").files = [pdfC];
elements.get("extraction-file").files = [jsonC];
elements.get("pdf-file").onchange();
elements.get("extraction-file").onchange();
assert.equal(uploads.length, uploadsBeforePendingSelection);
assert.equal(elements.get("edited-text").value, "replacement import page one");
assert.match(elements.get("source-state").textContent, /正在校对/);
assert.match(elements.get("source-state").textContent, /待载入/);
assert.match(elements.get("source-state").textContent, /source-b\.pdf/);
assert.match(elements.get("source-state").textContent, /source-c\.pdf/);

// Existing copy remains available against the active session while the next
// source is only pending.
await settleUntil(() => elements.get("copy-all").disabled === false);
clipboardText = "clipboard before pending selection";
const pendingCopy = elements.get("copy-all").onclick();
await pendingCopy;
assert.match(clipboardText, /replacement import page one/);
assert.doesNotMatch(clipboardText, /source-c/);

// A delayed prior-result import is invalidated when the pending source
// selection changes; it cannot replace the active session's draft.
elements.get("result-file").files = [{
  name: "late-pending-prior.json",
  arrayBuffer: async () => new TextEncoder().encode(
    JSON.stringify({schema: "tracefold.pdf-text-proofread.result"}),
  ).buffer,
}];
elements.get("result-file").onchange();
deferNextImport = true;
const stalePendingImport = elements.get("import-result").onclick();
elements.get("extraction-file").files = [jsonD];
elements.get("extraction-file").onchange();
deferredImport.resolve(response({
  status: "imported",
  sessionId: "session-b",
  importedDrafts: [{pageNumber1: 1, text: "stale pending import"}],
  appliedPageNumbers: [1],
  noOpPageNumbers: [],
  rawCorrectionsBytesVerified: false,
}));
await stalePendingImport;
assert.equal(elements.get("edited-text").value, "replacement import page one");
assert.doesNotMatch(elements.get("result").textContent, /stale pending import/);
assert.match(elements.get("source-state").textContent, /待载入/);

// Cancelling the switch confirmation leaves every draft and the active source
// untouched and performs no upload.
const uploadsBeforeCancelledSwitch = uploads.length;
const confirmsBeforeCancelledSwitch = confirmMessages.length;
confirmResult = false;
await elements.get("load").onclick();
assert.equal(uploads.length, uploadsBeforeCancelledSwitch);
assert.equal(confirmMessages.length, confirmsBeforeCancelledSwitch + 1);
assert.match(confirmMessages.at(-1), /当前会话有 1 页校对内容/);
assert.doesNotMatch(confirmMessages.at(-1), /未导出/);
assert.match(elements.get("status").textContent, /已取消载入待选来源/);
assert.equal(elements.get("edited-text").value, "replacement import page one");
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
assert.match(elements.get("source-state").textContent, /正在校对/);

// A candidate whose first page cannot be read is rejected before commit. The
// old session remains visible, editable, exportable and copyable.
confirmResult = true;
elements.get("extraction-file").files = [jsonC];
elements.get("extraction-file").onchange();
nextCreatedSessionId = "session-c";
nextSourceIdentity = {
  pdfSha256: "pdf-c",
  extractionSha256: "extraction-c",
  pageOneText: "C source first page",
  pageThreeText: "C source third page",
};
failNextFirstPageRead = true;
await elements.get("load").onclick();
assert.match(elements.get("status").textContent, /待载入来源无法核验/);
assert.match(elements.get("status").textContent, /当前校对会话/);
assert.equal(elements.get("edited-text").value, "replacement import page one");
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
assert.equal(elements.get("edited-text").disabled, false);
assert.match(elements.get("source-state").textContent, /正在校对/);
assert.match(elements.get("source-state").textContent, /source-b\.pdf/);

// Editing or changing the pending selection while candidate validation is in
// flight makes that old result stale. It cannot replace the active session.
firstPageReadRequested = 0;
deferNextFirstPageRead = true;
nextCreatedSessionId = "session-d";
nextSourceIdentity = {
  pdfSha256: "pdf-d",
  extractionSha256: "extraction-d",
  pageOneText: "D source first page",
  pageThreeText: "D source third page",
};
elements.get("pdf-file").files = [pdfD];
elements.get("extraction-file").files = [jsonD];
elements.get("pdf-file").onchange();
elements.get("extraction-file").onchange();
const delayedSwitch = elements.get("load").onclick();
await settleUntil(() => firstPageReadRequested >= 1);
elements.get("edited-text").value = "edit while replacement pending";
elements.get("edited-text").oninput();
elements.get("pdf-file").files = [pdfC];
elements.get("pdf-file").onchange();
deferredFirstPageRead.resolve();
await delayedSwitch;
assert.equal(elements.get("edited-text").value, "edit while replacement pending");
assert.match(elements.get("source-state").textContent, /source-b\.pdf/);
assert.match(elements.get("source-state").textContent, /source-c\.pdf/);
assert.doesNotMatch(elements.get("source-state").textContent, /正在校对：source-d/);

// Re-picking a new File object is not treated as a no-op by metadata alone.
// Server-side PDF/extraction SHA identity is checked, and equal bytes safely
// preserve the current session and drafts.
const pdfBReselected = {
  name: pdfB.name,
  size: pdfB.size,
  lastModified: pdfB.lastModified,
  arrayBuffer: async () => new Uint8Array([3]).buffer,
};
const jsonBReselected = {
  name: jsonB.name,
  size: jsonB.size,
  lastModified: jsonB.lastModified,
  arrayBuffer: async () => new Uint8Array([4]).buffer,
};
nextCreatedSessionId = "session-e";
elements.get("pdf-file").files = [pdfBReselected];
elements.get("extraction-file").files = [jsonBReselected];
elements.get("pdf-file").onchange();
elements.get("extraction-file").onchange();
await elements.get("load").onclick();
assert.match(elements.get("status").textContent, /身份和当前会话一致/);
assert.equal(elements.get("edited-text").value, "edit while replacement pending");
assert.match(elements.get("source-state").textContent, /source-b\.pdf/);

// Same name, length and timestamp does not imply same bytes. A lookalike file
// is uploaded and validated; different server SHA switches to a new session
// only after the first page has rendered and returned its text.
const pdfBLookalike = {
  name: pdfB.name,
  size: pdfB.size,
  lastModified: pdfB.lastModified,
  arrayBuffer: async () => new Uint8Array([9]).buffer,
};
const jsonBLookalike = {
  name: jsonB.name,
  size: jsonB.size,
  lastModified: jsonB.lastModified,
  arrayBuffer: async () => new Uint8Array([4]).buffer,
};
nextCreatedSessionId = "session-f";
nextSourceIdentity = {
  pdfSha256: "pdf-lookalike",
  extractionSha256: "extraction-b",
  pageOneText: "lookalike first page",
  pageThreeText: "lookalike third page",
};
failNextProofreadPages = true;
const uploadsBeforeLookalike = uploads.length;
elements.get("pdf-file").files = [pdfBLookalike];
elements.get("extraction-file").files = [jsonBLookalike];
elements.get("pdf-file").onchange();
elements.get("extraction-file").onchange();
const confirmsBeforeLookalike = confirmMessages.length;
await elements.get("load").onclick();
assert.equal(confirmMessages.length, confirmsBeforeLookalike + 1);
assert.equal(uploads.length, uploadsBeforeLookalike + 2);
assert.equal(elements.get("edited-text").value, "lookalike first page");
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：0 页");
assert.equal(elements.get("modified-pages-jump").disabled, true);
assert.match(elements.get("source-state").textContent, /正在校对/);
assert.doesNotMatch(elements.get("source-state").textContent, /待载入/);
assert.doesNotMatch(elements.get("edited-text").value, /replacement import/);

// The previous draft did not cross into the new session.
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, "lookalike third page");
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, "lookalike first page");

// A file-dialog/empty-selection state cannot destroy the active session.
const editedBeforeEmptySelection = elements.get("edited-text").value;
elements.get("pdf-file").files = [];
await elements.get("load").onclick();
assert.equal(elements.get("edited-text").value, editedBeforeEmptySelection);
assert.match(elements.get("status").textContent, /当前校对会话和草稿保持不变/);

// Corpus preparation failure remains retryable in the newly committed source.
await settleUntil(() =>
  elements.get("copy-state").dataset.state === "failed"
  && elements.get("copy-all").disabled === false);
const writesBeforePreparationRetry = clipboardWrites.length;
clipboardText = "clipboard before preparation retry";
await elements.get("copy-all").onclick();
assert.equal(clipboardWrites.length, writesBeforePreparationRetry);
assert.equal(clipboardText, "clipboard before preparation retry");
await settleUntil(() =>
  elements.get("copy-state").dataset.state === "passed"
  && elements.get("copy-all").disabled === false);
elements.get("edited-text").value = "copy after successful retry";
elements.get("edited-text").oninput();
const readyCopy = elements.get("copy-all").onclick();
assert.equal(clipboardWrites.length, writesBeforePreparationRetry + 1);
assert.match(clipboardWrites.at(-1), /^copy after successful retry\n\n/);
await readyCopy;

// A PDF-only replacement still uses the existing explicit extraction flow and
// publishes the generated extraction link after the first page is ready.
nextCreatedSessionId = "session-g";
nextSourceIdentity = {
  pdfSha256: "pdf-g",
  extractionSha256: "extraction-g",
  pageOneText: "G source first page",
  pageThreeText: "G source third page",
};
elements.get("pdf-file").files = [pdfC];
elements.get("extraction-file").files = [];
elements.get("pdf-file").onchange();
elements.get("extraction-file").onchange();
await elements.get("load").onclick();
assert.equal(pdfExtractionCall, 1);
assert.match(elements.get("status").textContent, /已从 PDF 副本提取 2 个可文本页/);
assert.equal(elements.get("edited-text").value, "G source first page");
assert.equal(
  elements.get("result").children.some(
    (child) => child.id === "a"
      && child.href === "/api/sessions/session-g/extraction",
  ),
  true,
);

// Restoring the current page uses the verified extraction text for that exact
// physical page. Cancel and a later manual edit do not leak an undo operation
// into a different page or source.
const restoreOriginalButton = elements.get("restore-original");
const undoRestoreOriginalButton =
  elements.get("undo-restore-original");
const pageOneOriginal = elements.get("original-text").value;
assert.equal(restoreOriginalButton.disabled, true);
assert.equal(undoRestoreOriginalButton.hidden, true);

const editedForRestore = elements.get("edited-text");
editedForRestore.value = "line one\nline two";
editedForRestore.oninput();
assert.equal(restoreOriginalButton.disabled, false);
assert.equal(undoRestoreOriginalButton.hidden, true);
const restoreConfirmCalls = confirmMessages.length;
confirmResult = false;
restoreOriginalButton.onclick();
assert.equal(confirmMessages.length, restoreConfirmCalls + 1);
assert.match(confirmMessages.at(-1), /其他物理页保持不变/);
assert.equal(editedForRestore.value, "line one\nline two");
assert.match(elements.get("page-state").textContent, /已取消恢复/);

confirmResult = true;
restoreOriginalButton.onclick();
assert.equal(editedForRestore.value, pageOneOriginal);
assert.equal(restoreOriginalButton.disabled, true);
assert.equal(undoRestoreOriginalButton.hidden, false);
assert.equal(undoRestoreOriginalButton.disabled, false);
assert.equal(windowListeners.has("beforeunload"), false);
undoRestoreOriginalButton.onclick();
assert.equal(editedForRestore.value, "line one\nline two");
assert.equal(undoRestoreOriginalButton.hidden, true);
assert.equal(windowListeners.has("beforeunload"), true);

// A manual edit after restore invalidates the one-shot undo.
restoreOriginalButton.onclick();
editedForRestore.value = "edited after restore";
editedForRestore.oninput();
assert.equal(undoRestoreOriginalButton.hidden, true);

editedForRestore.value = "restored elsewhere";
editedForRestore.oninput();
restoreOriginalButton.onclick();
assert.equal(undoRestoreOriginalButton.hidden, false);
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(undoRestoreOriginalButton.hidden, true);
const pageThreeBeforeStaleUndo = elements.get("edited-text").value;
undoRestoreOriginalButton.onclick();
assert.equal(
  elements.get("edited-text").value,
  pageThreeBeforeStaleUndo,
);

// Restoring page one leaves another page's draft untouched.
elements.get("edited-text").value = "other page draft";
elements.get("edited-text").oninput();
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
elements.get("edited-text").value = "page one draft";
elements.get("edited-text").oninput();
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：2 页");
restoreOriginalButton.onclick();
assert.equal(elements.get("edited-text").value, pageOneOriginal);
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：1 页");
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, "other page draft");
elements.get("edited-text").value = "G source third page";
elements.get("edited-text").oninput();
assert.equal(elements.get("modified-pages-count").textContent, "已修改页：0 页");
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
assert.equal(elements.get("edited-text").value, pageOneOriginal);
assert.equal(restoreOriginalButton.disabled, true);
assert.equal(windowListeners.has("beforeunload"), false);

// A page with a recoverable export does not hide another unsaved page. The
// browser leave event only requests confirmation and performs no cleanup.
const editedForExit = elements.get("edited-text");
assert.equal(windowListeners.has("beforeunload"), false);
editedForExit.value = "unexported first page";
editedForExit.oninput();
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
editedForExit.value = "exported third page";
editedForExit.oninput();
await settleUntil(() =>
  elements.get("export").disabled === false
  && elements.get("export-all").disabled === false);

deferNextExport = false;
const immediateExportsBefore = immediateExportCalls;
void elements.get("export").onclick();
await settleUntil(() => immediateExportCalls === immediateExportsBefore + 1);
await settleUntil(() =>
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("已导出物理第 3 页"),
  )
  && elements.get("export-all").disabled === false).catch((error) => {
    throw new Error(
      `${error.message}; status=${elements.get("result").textContent};` +
      ` exportAllDisabled=${elements.get("export-all").disabled};` +
      ` immediateExports=${immediateExportCalls};` +
      ` gateAccepts=${JSON.stringify(gateAcceptCalls.slice(-4))}`,
    );
  });
assert.equal(
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("已导出物理第 3 页"),
  ),
  true,
);
const stillProtectedAfterSinglePageExport = {
  defaultPrevented: false,
  preventDefault() {
    this.defaultPrevented = true;
  },
  returnValue: undefined,
};
windowListeners.get("beforeunload")(stillProtectedAfterSinglePageExport);
assert.equal(stillProtectedAfterSinglePageExport.defaultPrevented, true);

elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
void elements.get("export").onclick();
await settleUntil(() =>
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("已导出物理第 1 页"),
  )
  && elements.get("export-all").disabled === false);
assert.equal(
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("已导出物理第 1 页"),
  ),
  true,
);
const twoSingleExportsBeforeUnload = {
  defaultPrevented: false,
  preventDefault() {
    this.defaultPrevented = true;
  },
  returnValue: undefined,
};
windowListeners.get("beforeunload")(twoSingleExportsBeforeUnload);
assert.equal(twoSingleExportsBeforeUnload.defaultPrevented, true);
const destroysBeforePersistedPageHide = pdfDestroyCall;
windowListeners.get("pagehide")({persisted: true});
assert.equal(pdfDestroyCall, destroysBeforePersistedPageHide);
assert.equal(editedForExit.value, "unexported first page");
assert.equal(windowListeners.has("beforeunload"), true);

void elements.get("export-all").onclick();
await settleUntil(() =>
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("已另存"),
  )
  && elements.get("export-all").disabled === false);
assert.equal(windowListeners.has("beforeunload"), false);

editedForExit.value = "G source first page";
editedForExit.oninput();
assert.equal(windowListeners.has("beforeunload"), true);

elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
editedForExit.value = "G source third page";
editedForExit.oninput();
assert.equal(windowListeners.has("beforeunload"), false);

// A single-page export updates only that page's fallback snapshot. It must not
// erase the separate whole-session baseline diff state: after a full batch
// snapshot is followed by reverting every page to the original input, exporting
// an already-original page and then changing one page must still require the
// leave confirmation because that mixed draft is not any complete baseline.
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
editedForExit.value = "whole snapshot A1";
editedForExit.oninput();
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
editedForExit.value = "whole snapshot B1";
editedForExit.oninput();
void elements.get("export-all").onclick();
await settleUntil(() =>
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("已另存"),
  )
  && elements.get("export-all").disabled === false);
assert.equal(windowListeners.has("beforeunload"), false);

elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
editedForExit.value = "G source third page";
editedForExit.oninput();
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
editedForExit.value = "G source first page";
editedForExit.oninput();
assert.equal(windowListeners.has("beforeunload"), false);

await elements.get("export").onclick();
assert.equal(
  elements.get("result").children.some(
    (child) => String(child.textContent).includes("已导出物理第 1 页"),
  ),
  true,
);

editedForExit.value = "whole snapshot A1";
editedForExit.oninput();
assert.equal(windowListeners.has("beforeunload"), true);
const mixedAfterSinglePageOriginalExport = {
  defaultPrevented: false,
  preventDefault() {
    this.defaultPrevented = true;
  },
  returnValue: undefined,
};
windowListeners.get("beforeunload")(mixedAfterSinglePageOriginalExport);
assert.equal(mixedAfterSinglePageOriginalExport.defaultPrevented, true);

editedForExit.value = "G source first page";
editedForExit.oninput();
assert.equal(windowListeners.has("beforeunload"), false);
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();

// A successful prior-result import is itself a recoverable snapshot.
assert.equal(elements.get("edited-text").value, "G source third page");
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
editedForExit.value = "dirty before import";
editedForExit.oninput();
elements.get("result-file").files = [{
  name: "recoverable-prior.json",
  arrayBuffer: async () => new TextEncoder().encode(
    JSON.stringify({schema: "tracefold.pdf-text-proofread.result"}),
  ).buffer,
}];
confirmResult = true;
const importCallsBeforeRecoverableSnapshot = importCall;
await elements.get("import-result").onclick();
assert.equal(importCall, importCallsBeforeRecoverableSnapshot + 1);
assert.equal(windowListeners.has("beforeunload"), false);

// The explicit shutdown cancellation sends zero requests. A failed request is
// reported truthfully and restores the complete editing surface. Once a real
// request starts, editing stays locked until its response is known.
editedForExit.value = "shutdown protected draft";
editedForExit.oninput();
assert.equal(windowListeners.has("beforeunload"), true);
const shutdownCallsBeforeCancel = shutdownCall;
confirmResult = false;
await elements.get("shutdown").onclick();
assert.equal(shutdownCall, shutdownCallsBeforeCancel);
assert.match(elements.get("status").textContent, /已取消关闭本地入口/);
assert.equal(editedForExit.value, "shutdown protected draft");

confirmResult = true;
failNextShutdown = true;
const shutdownCallsBeforeFailure = shutdownCall;
await elements.get("shutdown").onclick();
assert.equal(shutdownCall, shutdownCallsBeforeFailure + 1);
assert.match(elements.get("status").textContent, /synthetic_shutdown_failure/);
assert.equal(elements.get("edited-text").disabled, false);
assert.equal(elements.get("shutdown").disabled, false);
assert.equal(elements.get("edited-text").value, "shutdown protected draft");

unexpectedNextShutdown = true;
const shutdownCallsBeforeUnexpected = shutdownCall;
await elements.get("shutdown").onclick();
assert.equal(shutdownCall, shutdownCallsBeforeUnexpected + 1);
assert.match(elements.get("status").textContent, /shutdown_response_200/);
assert.equal(elements.get("edited-text").disabled, false);
assert.equal(elements.get("edited-text").value, "shutdown protected draft");

failNextShutdownNetwork = true;
const shutdownCallsBeforeNetworkFailure = shutdownCall;
await elements.get("shutdown").onclick();
assert.equal(shutdownCall, shutdownCallsBeforeNetworkFailure + 1);
assert.match(
  elements.get("status").textContent,
  /synthetic shutdown network failure/,
);
assert.equal(elements.get("edited-text").disabled, false);
assert.equal(elements.get("edited-text").value, "shutdown protected draft");

deferNextShutdown = true;
const shutdownCallsBeforePending = shutdownCall;
const pendingShutdown = elements.get("shutdown").onclick();
await settleUntil(() =>
  shutdownCall === shutdownCallsBeforePending + 1
  && elements.get("edited-text").disabled === true);
assert.equal(elements.get("shutdown").disabled, true);
assert.equal(elements.get("edited-text").value, "shutdown protected draft");
deferredShutdown.resolve(response({status: "stopping"}));
await pendingShutdown;
assert.match(
  elements.get("status").textContent,
  /本地入口已接受停止请求/,
);
assert.equal(windowListeners.has("beforeunload"), false);

const destroysBeforeActualPageHide = pdfDestroyCall;
windowListeners.get("pagehide")({persisted: false});
await settleUntil(() => pdfDestroyCall === destroysBeforeActualPageHide + 1);

console.log(JSON.stringify({
  status: "Passed",
  staleLoadIgnored: true,
  stalePageExportIgnored: true,
  newSessionPreserved: true,
  batchSnapshotSurvivesPageSwitch: true,
  nonExtractablePageNotDrafted: true,
  draftSearchOpenedPhysicalPage: true,
  duplicateLabelsDoNotCrossPages: true,
  cappedResultsSeparateDisplayedAndTotal: true,
  staleResultClickDoesNotNavigate: true,
  repeatedHitSelectsExactTextareaRange: true,
  samePageSelectionDoesNotRenderOrReadAgain: true,
  staleExactTextMatchDoesNotMoveCursor: true,
  modifiedLineNotInOriginalRefused: true,
  modifiedPageUniqueWholeLineMapped: true,
  staleDraftOriginalLocationRejected: true,
  originalPageUsesFrozenTextLayer: true,
  textLayerFailureLeavesNoTemporaryLayer: true,
  userUnitAndRotationReachTextLayer: true,
  zoomReappliesOriginalPageLocation: true,
  pageChangeClearsOriginalPageLocation: true,
  scrollTargetsHighlightRect: true,
  revertedDraftRemovedFromSearch: true,
  nonExtractablePageNotSearched: true,
  copyAllUsesCurrentDrafts: true,
  copyAllPreservesDraftOnDeniedClipboard: true,
  copyAllHonorsActiveEmptyPage: true,
  copyAllIncludesImportedDraft: true,
  clipboardReads: 0,
  copyPreparationStatusVisible: true,
  copyPreparationFailureRetriable: true,
  copyFirstReadyClickWritesWithoutAwait: true,
  pendingSourcePreservesActiveSessionAndDrafts: true,
  cancelledSourceSwitchPreservedState: true,
  confirmationDoesNotClaimUnexported: true,
  sourceSwitchHintInSelectionArea: true,
  sourceSwitchHintMovedOutOfPageHint: true,
  importConfirmationDoesNotClaimUnexported: true,
  failedCandidateFirstPagePreservedActiveSession: true,
  staleCandidateAfterEditOrSelectionIgnored: true,
  sameBytesReselectionPreservedSession: true,
  sameMetadataDifferentBytesValidated: true,
  emptySelectionPreservedActiveSession: true,
  successfulSwitchClearedOldDrafts: true,
  delayedPendingImportIgnored: true,
  priorResultImportedAsDrafts: true,
  priorReplacementRequiresConfirmation: true,
  priorReplacementCancelPreservedDrafts: true,
  loadedSessionReloadPreservedDrafts: true,
  committedImportRefreshFailureReportedTruthfully: true,
  pdfOnlyExtractionGeneratedArtifact: true,
  modifiedPagesIncrementalIdentity: true,
  modifiedJumpVisiblePhysicalPageFeedback: true,
  staleModifiedJumpCannotOverwriteLaterPage: true,
  sourceSwitchFailurePreservesModifiedPages: true,
  successfulSourceSwitchClearsModifiedPages: true,
  exportDoesNotClearModifiedPages: true,
  actualProofreadHandler: true,
  restorePageOriginalConfirmCancel: true,
  restorePageOriginalSupportsMultilineAndUndo: true,
  restorePageOriginalUndoInvalidatedByEditAndPageChange: true,
  restorePageOriginalLeavesOtherPageUnchanged: true,
  beforeUnloadProtectsUnrecoverableDraft: true,
  bfcachePageHideKeepsCurrentState: true,
  singlePageExportDoesNotCoverOtherModifiedPages: true,
  separateSinglePageExportsAreNotMerged: true,
  actualWholeSessionExportClearsExitGuard: true,
  mixedBaselineAndOriginalPagesRemainProtected: true,
  singlePageExportAfterFullRevertCannotEraseWholeSnapshotBaseline: true,
  allPagesRevertedToOriginalClearsExitGuard: true,
  importedSnapshotClearsExitGuard: true,
  shutdownCancelSendsNoRequest: true,
  shutdownFailureIsReportedAndRestoresEditing: true,
  shutdownUnexpectedResponseKeepsDraftAndEditing: true,
  shutdownNetworkFailureKeepsDraftAndEditing: true,
  shutdownPendingLocksEditingUntilStoppingResponse: true,
  actualPageHideReleasesPdfDocument: true,
}));
