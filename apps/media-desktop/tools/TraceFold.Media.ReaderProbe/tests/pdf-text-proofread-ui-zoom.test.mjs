import assert from "node:assert/strict";
import { promises as fs } from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath, pathToFileURL } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const resolveWebPath = (environmentName, fileName) =>
  process.env[environmentName]
    ? path.resolve(process.env[environmentName])
    : path.resolve(here, "../web", fileName);
const sourcePath = resolveWebPath(
  "PROOFREAD_SOURCE_PATH",
  "proofread.js",
);
const htmlPath = resolveWebPath(
  "PROOFREAD_HTML_PATH",
  "proofread.html",
);
const cssPath = resolveWebPath(
  "PROOFREAD_CSS_PATH",
  "proofread.css",
);
const modulePath = (environmentName, fileName) =>
  process.env[environmentName]
    ? path.resolve(process.env[environmentName])
    : path.resolve(here, "../web", fileName);
const { createPageDraftStore, listModifiedPages } = await import(pathToFileURL(
  modulePath("PROOFREAD_DRAFTS_PATH", "proofread-drafts.js"),
).href);
const {
  collectPdfTextHighlightRects,
  createPdfTextRangeForItems,
  mapPdfTextSearchHitToItems,
  mapPdfTextSearchHitToItemsUsingUniqueLine,
  normalizeProofreadTextForTextarea,
  resolveProofreadSearchHitSelection,
  searchProofreadPages,
} = await import(pathToFileURL(
  modulePath("PROOFREAD_SEARCH_PATH", "proofread-search.js"),
).href);
const { createPageRequestGate } = await import(pathToFileURL(
  modulePath("PROOFREAD_STATE_PATH", "proofread-state.js"),
).href);
const { composeProofreadText } = await import(pathToFileURL(
  modulePath("PROOFREAD_COPY_PATH", "proofread-copy.js"),
).href);
const proofreadZoom = await import(pathToFileURL(
  modulePath("PROOFREAD_ZOOM_PATH", "proofread-zoom.js"),
).href);
let source = await fs.readFile(sourcePath, "utf8");
const pageHtml = await fs.readFile(htmlPath, "utf8");
const pageCss = await fs.readFile(cssPath, "utf8");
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

assert.match(pageHtml, /id="zoom-select" disabled/);
assert.match(pageHtml, /<option value="100" selected>100%<\/option>/);
assert.match(pageHtml, /<option value="150">150%<\/option>/);
assert.match(pageHtml, /<option value="200">200%<\/option>/);
assert.match(
  pageCss,
  /#pdf-viewport\{[^}]*overflow:auto[^}]*display:block/,
);
assert.match(
  pageCss,
  /#pdf-viewport canvas\{[^}]*max-width:none[^}]*margin-inline:auto/,
);
assert.match(
  pageCss,
  /--font-height:0/,
);
assert.match(
  pageCss,
  /--scale-x:1/,
);
assert.match(
  pageCss,
  /--rotate:0deg/,
);
assert.match(
  pageCss,
  /--min-font-size:1/,
);
assert.match(
  pageCss,
  /\.pdfProofreadTextLayer\[data-main-rotation="90"\]\{transform:rotate\(90deg\)/,
);
assert.match(
  pageCss,
  /\.pdfProofreadTextLayer\[data-main-rotation="180"\]\{transform:rotate\(180deg\)/,
);
assert.match(
  pageCss,
  /\.pdfProofreadTextLayer\[data-main-rotation="270"\]\{transform:rotate\(270deg\)/,
);

class FakeElement {
  constructor(id = "", tagName = "") {
    this.id = id;
    this.tagName = tagName;
    this.files = [];
    this._value = "";
    this.disabled = false;
    this.textContent = "";
    this.dataset = {};
    this.children = [];
    this.style = {};
    this.onclick = null;
    this.onchange = null;
    this.oninput = null;
    this.selectionStart = 0;
    this.selectionEnd = 0;
    this.replaceChildrenCalls = 0;
    this.clientWidth = 280;
    this.clientHeight = 520;
  }
  get value() {
    return this._value;
  }
  set value(next) {
    this._value = String(next);
    if (this._value === "") this.files = [];
  }
  append(...values) {
    this.children.push(...values);
  }
  replaceChildren(...values) {
    this.replaceChildrenCalls += 1;
    this.children = [...values];
  }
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
  getContext() {
    return {};
  }
}

const ids = [
  "status", "source-state", "page-state", "result", "page-select",
  "zoom-select", "zoom-state", "edited-text", "export", "export-all",
  "copy-all", "copy-state", "pdf-file", "extraction-file", "load",
  "shutdown", "result-file", "import-result", "original-text", "page-meta",
  "pdf-viewport", "search-query", "search-button", "search-state",
  "search-results", "pdf-location-state", "modified-pages-count",
  "modified-pages-select",
  "modified-pages-jump", "modified-pages-state",
];
const elements = new Map(ids.map((id) => [id, new FakeElement(id)]));
let canvasSequence = 0;
const document = {
  getElementById: (id) => elements.get(id),
  createElement: (tag) => {
    const element = new FakeElement("", tag);
    if (tag === "canvas") element.canvasSequence = ++canvasSequence;
    return element;
  },
  createTextNode: (text) => ({textContent: text}),
};
const displayedPage = () => elements.get("pdf-viewport").children[0];
const displayedCanvas = () =>
  displayedPage()?.children.find((child) => child.tagName === "canvas");
elements.get("zoom-select").value = "100";
elements.get("page-select").value = "1";

let sessionCounter = 0;
let getDocumentCalls = 0;
let canvasElementsCreated = 0;
let oversizeNextViewport = false;
let oversizeViewportAttempts = 0;
let rejectNextRender = false;
let nextRenderGate = null;
const deferredRenderByPage = new Map();
let confirmResult = true;
const uploads = [];
const renderCalls = [];
const identityBySession = new Map();

function deferNextRender() {
  let resolve;
  let reject;
  const promise = new Promise((resolveValue, rejectValue) => {
    resolve = resolveValue;
    reject = rejectValue;
  });
  nextRenderGate = {
    promise,
    resolve,
    reject,
    canceled: false,
    call: null,
  };
  return nextRenderGate;
}

function deferRenderFor(sessionId, pageNumber1) {
  let resolve;
  let reject;
  const promise = new Promise((resolveValue, rejectValue) => {
    resolve = resolveValue;
    reject = rejectValue;
  });
  const gate = {
    promise,
    resolve,
    reject,
    canceled: false,
    call: null,
  };
  deferredRenderByPage.set(`${sessionId}:${pageNumber1}`, gate);
  return gate;
}

function pdfPageFor(pageNumber1, sessionId) {
  return {
    pageNumber1,
    sessionId,
    getViewport: ({scale}) => {
      let factor = 1;
      if (oversizeNextViewport) {
        oversizeNextViewport = false;
        factor = 5000;
      }
      if (oversizeViewportAttempts > 0) {
        oversizeViewportAttempts -= 1;
        factor = 5000;
      }
      return {
        width: 300 * scale * factor,
        height: 200 * scale * factor,
        scale: scale * factor,
        rotation: 0,
        rawDims: {
          pageWidth: 300,
          pageHeight: 200,
          pageX: 0,
          pageY: 0,
        },
      };
    },
    render: (options) => {
      const call = {
        pageNumber1,
        sessionId,
        scale: options.viewport.width / 300,
        canvas: options.canvas,
      };
      renderCalls.push(call);
      if (rejectNextRender) {
        rejectNextRender = false;
        return {
          promise: Promise.reject(new Error("synthetic zoom failure")),
          cancel() {},
        };
      }
      const key = `${sessionId}:${pageNumber1}`;
      const gate = deferredRenderByPage.get(key) ?? nextRenderGate;
      if (gate) {
        if (deferredRenderByPage.get(key) === gate) {
          deferredRenderByPage.delete(key);
        }
        if (nextRenderGate === gate) nextRenderGate = null;
        gate.call = call;
        return {
          promise: gate.promise,
          cancel() {
            gate.canceled = true;
            const error = new Error("render canceled");
            error.name = "RenderingCancelledError";
            gate.reject(error);
          },
        };
      }
      return {
        promise: Promise.resolve(),
        cancel() {},
      };
    },
  };
}

function response(value, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    text: async () => JSON.stringify(value),
    json: async () => value,
  };
}

const fetch = async (url, options = {}) => {
  const pathname = new URL(url, "http://127.0.0.1").pathname;
  if (pathname === "/api/sessions" && options.method === "POST") {
    sessionCounter += 1;
    const id = `session-${sessionCounter}`;
    identityBySession.set(id, sessionCounter === 1
      ? {
        pdfSha256: "pdf-a",
        extractionSha256: "extraction-a",
        pageOneText: "A source text",
        pageThreeText: "A page three text",
      }
      : {
        pdfSha256: "pdf-b",
        extractionSha256: "extraction-b",
        pageOneText: "B source text",
        pageThreeText: "B page three text",
      });
    return response({status: "created", sessionId: id}, 201);
  }
  if (
    (pathname.endsWith("/pdf") || pathname.endsWith("/extraction"))
    && options.method === "PUT"
  ) {
    uploads.push(pathname);
    return response({status: "stored"}, 201);
  }
  if (pathname.endsWith("/pages")) {
    const sessionId = pathname.split("/")[3];
    return response({
      status: "ready",
      sessionId,
      ...identityBySession.get(sessionId),
      pages: [
        {pageIndex0: 0, pageNumber1: 1, pageLabel: "1", labelOccurrences: 1, textState: "ExtractableText"},
        {pageIndex0: 1, pageNumber1: 2, pageLabel: "2", labelOccurrences: 1, textState: "NoExtractableText"},
        {pageIndex0: 2, pageNumber1: 3, pageLabel: "3", labelOccurrences: 1, textState: "ExtractableText"},
      ],
    });
  }
  if (pathname.match(/\/page\/[123]$/)) {
    const sessionId = pathname.split("/")[3];
    const identity = identityBySession.get(sessionId);
    const pageNumber1 = Number(pathname.split("/").at(-1));
    return response({
      status: "page",
      pageNumber1,
      pageLabel: String(pageNumber1),
      labelOccurrences: 1,
      textState: pageNumber1 === 2
        ? "NoExtractableText"
        : "ExtractableText",
      text: pageNumber1 === 1
        ? identity.pageOneText
        : pageNumber1 === 3
          ? identity.pageThreeText
          : "",
    });
  }
  if (pathname.endsWith("/proofread-pages")) {
    const sessionId = pathname.split("/")[3];
    const identity = identityBySession.get(sessionId);
    return response({
      status: "ready",
      sessionId,
      pdfSha256: identity.pdfSha256,
      extractionSha256: identity.extractionSha256,
      pages: [
        {pageNumber1: 1, textState: "ExtractableText", text: identity.pageOneText},
        {pageNumber1: 2, textState: "NoExtractableText", text: ""},
        {pageNumber1: 3, textState: "ExtractableText", text: identity.pageThreeText},
      ],
    });
  }
  throw new Error(`Unexpected fetch: ${options.method ?? "GET"} ${pathname}`);
};

const pdfjs = {
  GlobalWorkerOptions: {},
  getDocument: ({url}) => {
    getDocumentCalls += 1;
    const sessionId = url.split("/")[3];
    return {
      promise: Promise.resolve({
        getPage: async (pageNumber1) => {
          return pdfPageFor(pageNumber1, sessionId);
        },
        destroy: async () => {},
      }),
    };
  },
};

const originalCreateElement = document.createElement;
document.createElement = (tag) => {
  const value = originalCreateElement(tag);
  if (tag === "canvas") canvasElementsCreated += 1;
  return value;
};

const context = vm.createContext({
  __pdfjs: pdfjs,
  __proofreadState: {createPageRequestGate},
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
  navigator: {clipboard: {writeText: async () => {}}},
  window: {devicePixelRatio: 2},
  fetch,
  confirm: () => confirmResult,
  TextDecoder,
  TextEncoder,
  addEventListener: () => {},
  console,
  setTimeout,
  clearTimeout,
});
const module = new vm.SourceTextModule(source, {context, identifier: sourcePath});
await module.link(() => {
  throw new Error("Unexpected module dependency");
});
await module.evaluate();

async function settleUntil(predicate, label) {
  for (let attempt = 0; attempt < 40; attempt += 1) {
    await Promise.resolve();
    await new Promise((resolve) => setImmediate(resolve));
    if (predicate()) return;
  }
  throw new Error(`DOM state did not settle: ${label}`);
}

const pdfA = {
  name: "source-a.pdf",
  arrayBuffer: async () => new Uint8Array([1]).buffer,
};
const jsonA = {
  name: "source-a.json",
  arrayBuffer: async () => new Uint8Array([2]).buffer,
};
elements.get("pdf-file").files = [pdfA];
elements.get("extraction-file").files = [jsonA];
await elements.get("load").onclick();
await settleUntil(
  () => elements.get("edited-text").value === "A source text",
  "initial source",
);
assert.equal(renderCalls.at(-1).scale, 1.2);
assert.equal(elements.get("zoom-select").value, "100");
assert.equal(elements.get("zoom-select").disabled, false);

elements.get("edited-text").value = "zoom-preserved draft";
elements.get("edited-text").selectionStart = 4;
elements.get("edited-text").selectionEnd = 12;
elements.get("search-state").textContent = "search presentation stays";
const sourceUploadsBeforeZoom = uploads.length;
const documentCallsBeforeZoom = getDocumentCalls;
const pageOneCanvas = displayedCanvas();
const viewportReplacementsBeforeZoom =
  elements.get("pdf-viewport").replaceChildrenCalls;
elements.get("zoom-select").value = "200";
await elements.get("zoom-select").onchange();

assert.equal(renderCalls.at(-1).scale, 2.4);
assert.equal(renderCalls.at(-1).pageNumber1, 1);
assert.notEqual(displayedCanvas(), pageOneCanvas);
assert.equal(
  displayedCanvas(),
  renderCalls.at(-1).canvas,
);
assert.equal(displayedCanvas().style.width, "720px");
assert.equal(displayedCanvas().style.height, "480px");
assert.equal(displayedCanvas().width, 1440);
assert.equal(displayedCanvas().height, 960);
assert.equal(displayedPage().style["--scale-factor"], "2.4");
assert.equal(
  elements.get("pdf-viewport").replaceChildrenCalls,
  viewportReplacementsBeforeZoom + 1,
);
assert.equal(elements.get("edited-text").value, "zoom-preserved draft");
assert.equal(elements.get("edited-text").selectionStart, 4);
assert.equal(elements.get("edited-text").selectionEnd, 12);
assert.equal(elements.get("page-select").value, "1");
assert.equal(elements.get("original-text").value, "A source text");
assert.equal(
  elements.get("search-state").textContent,
  "search presentation stays",
);
assert.equal(uploads.length, sourceUploadsBeforeZoom);
assert.equal(getDocumentCalls, documentCallsBeforeZoom);
assert.match(elements.get("zoom-state").textContent, /200%/);

elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(renderCalls.at(-1).pageNumber1, 3);
assert.equal(renderCalls.at(-1).scale, 2.4);
assert.equal(elements.get("edited-text").value, "A page three text");

elements.get("zoom-select").value = "100";
await elements.get("zoom-select").onchange();
assert.equal(renderCalls.at(-1).scale, 1.2);
assert.equal(elements.get("edited-text").value, "A page three text");
const pageThreeCanvas = displayedCanvas();

const staleGate = deferNextRender();
elements.get("zoom-select").value = "150";
const staleZoom = elements.get("zoom-select").onchange();
await settleUntil(() => staleGate.call !== null, "deferred zoom render");
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
assert.equal(elements.get("page-select").value, "1");
assert.equal(elements.get("edited-text").value, "zoom-preserved draft");
assert.equal(displayedCanvas(), renderCalls.at(-1).canvas);
assert.notEqual(displayedCanvas(), pageThreeCanvas);
staleGate.resolve();
await staleZoom;
assert.equal(displayedCanvas(), renderCalls.at(-1).canvas);

const lastGoodCanvas = displayedCanvas();
const lastGoodZoom = elements.get("zoom-select").value;
const lastGoodText = elements.get("edited-text").value;
rejectNextRender = true;
elements.get("zoom-select").value = "200";
await elements.get("zoom-select").onchange();
assert.equal(displayedCanvas(), lastGoodCanvas);
assert.equal(elements.get("zoom-select").value, lastGoodZoom);
assert.equal(elements.get("edited-text").value, lastGoodText);
assert.match(elements.get("zoom-state").textContent, /未应用/);

const canvasCountBeforeBudget = canvasElementsCreated;
oversizeNextViewport = true;
elements.get("zoom-select").value = "200";
await elements.get("zoom-select").onchange();
assert.equal(canvasElementsCreated, canvasCountBeforeBudget);
assert.equal(displayedCanvas(), lastGoodCanvas);
assert.equal(elements.get("zoom-select").value, lastGoodZoom);
assert.match(elements.get("zoom-state").textContent, /预览预算/);

elements.get("zoom-select").value = "200";
await elements.get("zoom-select").onchange();
assert.equal(renderCalls.at(-1).scale, 2.4);
oversizeNextViewport = true;
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(elements.get("page-select").value, "3");
assert.equal(elements.get("zoom-select").value, "100");
assert.equal(elements.get("edited-text").value, "A page three text");
assert.match(elements.get("zoom-state").textContent, /已回落到 100%/);

elements.get("edited-text").value = "page three survives failed render";
elements.get("edited-text").oninput();
oversizeViewportAttempts = 1;
elements.get("page-select").value = "1";
await elements.get("page-select").onchange();
assert.equal(elements.get("page-select").value, "1");
assert.equal(elements.get("page-select").disabled, false);
assert.equal(elements.get("zoom-select").disabled, true);
assert.equal(elements.get("zoom-select").value, "100");
assert.match(elements.get("zoom-state").textContent, /100% 仍超过/);
assert.match(elements.get("page-state").textContent, /读取失败/);
elements.get("page-select").value = "3";
await elements.get("page-select").onchange();
assert.equal(
  elements.get("edited-text").value,
  "page three survives failed render",
);
assert.equal(elements.get("zoom-select").disabled, false);

const activeRenderGate = deferRenderFor("session-1", 3);
elements.get("zoom-select").value = "150";
const activeZoom = elements.get("zoom-select").onchange();
await settleUntil(() => activeRenderGate.call !== null, "active zoom render");
elements.get("pdf-file").files = [{
  name: "candidate-b.pdf",
  arrayBuffer: async () => new Uint8Array([5]).buffer,
}];
elements.get("extraction-file").files = [{
  name: "candidate-b.json",
  arrayBuffer: async () => new Uint8Array([6]).buffer,
}];
elements.get("pdf-file").onchange();
elements.get("extraction-file").onchange();
confirmResult = true;
const candidateRenderGate = deferRenderFor("session-2", 1);
const candidateLoad = elements.get("load").onclick();
await settleUntil(
  () => candidateRenderGate.call !== null,
  "candidate first-page render",
);
assert.equal(activeRenderGate.canceled, false);
elements.get("edited-text").value = "edit while candidate preview waits";
elements.get("edited-text").oninput();
activeRenderGate.resolve();
await activeZoom;
assert.equal(displayedCanvas(), activeRenderGate.call.canvas);
candidateRenderGate.resolve();
await candidateLoad;
assert.equal(elements.get("page-select").value, "3");
assert.equal(
  elements.get("edited-text").value,
  "edit while candidate preview waits",
);
assert.match(elements.get("status").textContent, /草稿发生变化/);

const sourceSwitchGate = deferNextRender();
elements.get("zoom-select").value = "150";
const sourceStaleZoom = elements.get("zoom-select").onchange();
await settleUntil(() => sourceSwitchGate.call !== null, "source-switch zoom");
elements.get("pdf-file").files = [{
  name: "source-b.pdf",
  arrayBuffer: async () => new Uint8Array([3]).buffer,
}];
elements.get("extraction-file").files = [{
  name: "source-b.json",
  arrayBuffer: async () => new Uint8Array([4]).buffer,
}];
elements.get("pdf-file").onchange();
elements.get("extraction-file").onchange();
oversizeNextViewport = true;
await elements.get("load").onclick();
await settleUntil(
  () => elements.get("edited-text").value === "B source text",
  "replacement source",
);
sourceSwitchGate.resolve();
await sourceStaleZoom;
assert.equal(elements.get("edited-text").value, "B source text");
assert.equal(elements.get("page-select").value, "1");
assert.equal(displayedCanvas(), renderCalls.at(-1).canvas);
assert.equal(renderCalls.at(-1).scale, 1.2);
assert.equal(elements.get("zoom-select").value, "100");
assert.match(elements.get("zoom-state").textContent, /已回落到 100%/);
assert.notEqual(displayedCanvas(), lastGoodCanvas);

console.log(JSON.stringify({
  status: "Passed",
  defaultScale: 1.2,
  zoom150Scale: 1.8,
  zoom200Scale: 2.4,
  textCursorAndDraftPreserved: true,
  pageSwitchUsesCurrentZoom: true,
  staleZoomCannotReplaceNewPage: true,
  renderFailureKeepsLastCanvas: true,
  budgetFailureAllocatesNoCanvas: true,
  pageSwitchFallsBackTo100: true,
  totalBudgetFailureStillAllowsPageReturn: true,
  candidatePreviewDoesNotCancelActiveRender: true,
  candidateFirstPageFallsBackTo100: true,
  sourceSwitchInvalidatesZoom: true,
  pdfDocumentReopenedByZoom: false,
  viewportOverflowUsesInlineStartWithCenteredShortCanvas: true,
  textLayerCssUsesFrozenScaleVariables: true,
  textLayerRotationCssPresent: true,
}));
