import assert from "node:assert/strict";
import { promises as fs } from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath, pathToFileURL } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const sourcePath = process.env.TRANSCRIPT_REVIEW_SOURCE
  ? path.resolve(process.env.TRANSCRIPT_REVIEW_SOURCE)
  : path.resolve(here, "../web/review.js");
const reviewCorePath = process.env.TRANSCRIPT_REVIEW_CORE
  ? path.resolve(process.env.TRANSCRIPT_REVIEW_CORE)
  : path.resolve(here, "../web/review-core.js");
const reviewCore = await import(pathToFileURL(reviewCorePath).href);
let source = await fs.readFile(sourcePath, "utf8");
source = source.replace(
  /import \{[\s\S]*?\} from "\/review-core\.js";/,
  "const {buildPlaybackSegmentIndex,bytesToBase64,cancelDeferredAudioSeek,captureExportSnapshot,createGenerationGate,findKeywordMatches,hashFileSha256,locatePlaybackSegment,playbackSegmentIsEmpty,playbackSegmentText,safeDownloadStem,selectKeywordMatch,seekAudioToSegment}=globalThis.__reviewCore;",
);

class FakeElement {
  constructor(id = "") {
    this.id = id;
    this._value = "";
    this.textContent = "";
    this.dataset = {};
    this.disabled = false;
    this.files = [];
    this.children = [];
    this.listeners = new Map();
    this.attributes = new Map();
    this.className = "";
    this.readyState = 1;
    this._currentTime = 0;
    this.currentTimeWrites = 0;
    this.duration = 10;
    this.src = "";
    this.clickCalls = 0;
    this.replaceChildrenCalls = 0;
  }
  get value() {
    return this._value;
  }
  set value(value) {
    this._value = String(value);
    if (this._value === "") this.files = [];
  }
  addEventListener(name, listener, options = {}) {
    const listeners = this.listeners.get(name) ?? [];
    listeners.push({listener, once: options.once === true});
    this.listeners.set(name, listeners);
  }
  removeEventListener(name, listener) {
    const listeners = this.listeners.get(name) ?? [];
    this.listeners.set(
      name,
      listeners.filter((entry) => entry.listener !== listener),
    );
  }
  dispatch(name) {
    const listeners = [...(this.listeners.get(name) ?? [])];
    for (const entry of listeners) {
      entry.listener();
      if (entry.once) this.removeEventListener(name, entry.listener);
    }
  }
  append(...values) {
    this.children.push(...values);
  }
  replaceChildren(...values) {
    this.replaceChildrenCalls += 1;
    this.children = [...values];
  }
  setAttribute(name, value) {
    this.attributes.set(name, String(value));
  }
  removeAttribute(name) {
    this.attributes.delete(name);
  }
  get currentTime() {
    return this._currentTime;
  }
  set currentTime(value) {
    this.currentTimeWrites += 1;
    this._currentTime = value;
  }
  load() {}
  click() {
    this.clickCalls += 1;
  }
  play() {}
  pause() {}
  focus() {}
  scrollIntoView() {}
  querySelector(selector) {
    const match = selector.match(
      /^textarea\[data-segment-index="(\d+)"\]$/,
    );
    if (!match) throw new Error(`Unsupported selector: ${selector}`);
    const walk = (node) => {
      if (
        node.children.length === 0
        && node.dataset?.segmentIndex === match[1]
      ) return node;
      for (const child of node.children ?? []) {
        const found = walk(child);
        if (found) return found;
      }
      return undefined;
    };
    return walk(this);
  }
}

const ids = [
  "status", "segments", "review-state", "audio-file", "segments-file",
  "segments-selection-state", "segments-pick",
  "resume-file", "resume-pick",
  "resume-file-status", "player", "audio-state", "current-segment",
  "locate-current", "locate-current-state",
  "format", "download-corrected", "download-export", "review-id",
  "keyword-query", "keyword-state", "keyword-previous", "keyword-next",
];
const elements = new Map(ids.map((id) => [id, new FakeElement(id)]));
const windowListeners = new Map();
const document = {
  getElementById: (id) => elements.get(id),
  createElement: (tag) => new FakeElement(tag),
};
const frames = [];
const encoder = new TextEncoder();
const decoder = new TextDecoder();

function bytesFor(marker) {
  return encoder.encode(JSON.stringify({fixture: marker}));
}

function fileFor(name, marker, metadata = {}) {
  const bytes = bytesFor(marker);
  return {
    name,
    size: metadata.size ?? bytes.byteLength,
    lastModified: metadata.lastModified ?? 1,
    arrayBuffer: async () => bytes.slice().buffer,
  };
}

function templateFor(marker) {
  const sha = marker.toLowerCase().padEnd(64, marker.toLowerCase()[0]);
  if (marker === "A") {
    return {
      sourceSha256: "a".repeat(64),
      corrections: [
        {
          segmentIndex: 0,
          expectedStartMs: 0,
          expectedEndMs: 1000,
          expectedText: "A original",
          correctedText: "A original",
        },
        {
          segmentIndex: 1,
          expectedStartMs: 1000,
          expectedEndMs: 2000,
          expectedText: "A second",
          correctedText: "A second",
        },
      ],
    };
  }
  return {
    sourceSha256: sha.slice(0, 64),
    corrections: [
      {
        segmentIndex: 0,
        expectedStartMs: 0,
        expectedEndMs: 1000,
        expectedText: `${marker} original`,
        correctedText: `${marker} original`,
      },
    ],
  };
}

function response(value, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => value,
  };
}

let confirmAnswer = true;
let confirmCalls = 0;
const failMarkers = new Set();
let heldMarker;
let releaseHeldPrepare;
let signalHeldPrepareStarted;
const prepareMarkers = [];
const exportBodies = [];

const fetch = async (url, options = {}) => {
  if (url === "/api/health") return response({reviewId: "source-switch"});
  if (url === "/api/prepare") {
    const marker = JSON.parse(decoder.decode(options.body)).fixture;
    prepareMarkers.push(marker);
    if (failMarkers.has(marker)) {
      return response({
        code: `prepare_${marker.toLowerCase()}_failed`,
        message: "synthetic prepare failure",
      }, 400);
    }
    const value = {
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: templateFor(marker).sourceSha256,
      normalizedSegmentJsonSha256: null,
      translationStatus: null,
      sourceSha256: templateFor(marker).sourceSha256,
      template: structuredClone(templateFor(marker)),
    };
    if (heldMarker === marker) {
      signalHeldPrepareStarted?.();
      signalHeldPrepareStarted = undefined;
      return await new Promise((resolve) => {
        releaseHeldPrepare = () => resolve(response(value));
      });
    }
    return response(value);
  }
  if (url === "/api/resume") {
    const template = templateFor("A");
    template.corrections[0].correctedText = "A resumed";
    return response({
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: "a".repeat(64),
      normalizedSegmentJsonSha256: null,
      translationStatus: null,
      sourceSha256: "a".repeat(64),
      correctionsApplied: 1,
      template,
    });
  }
  if (url === "/api/export") {
    const body = JSON.parse(options.body);
    exportBodies.push(body);
    return response({
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: body.corrections.sourceSha256,
      normalizedSegmentJsonSha256: null,
      translationStatus: null,
      sourceSha256: body.corrections.sourceSha256,
      correctedSha256: "d".repeat(64),
      correctionsApplied: 1,
      correctedJson: "{\"schemaVersion\":1,\"segments\":[]}\n",
      exportedText: "synthetic export\n",
    });
  }
  throw new Error(`Unexpected fetch: ${url}`);
};

const context = vm.createContext({
  __reviewCore: reviewCore,
  structuredClone,
  console,
  document,
  fetch,
  requestAnimationFrame: (callback) => {
    frames.push(callback);
    return frames.length;
  },
  URL: {
    createObjectURL: () => "blob:source-switch",
    revokeObjectURL: () => {},
  },
  Blob: class {},
  btoa: (value) => Buffer.from(value, "binary").toString("base64"),
  setTimeout,
  window: {
    addEventListener: (name, listener) =>
      windowListeners.set(name, listener),
    removeEventListener: (name, listener) => {
      if (windowListeners.get(name) === listener) {
        windowListeners.delete(name);
      }
    },
    confirm: () => {
      confirmCalls += 1;
      return confirmAnswer;
    },
  },
});
const module = new vm.SourceTextModule(source, {context, identifier: sourcePath});
await module.link(() => {
  throw new Error("Unexpected module dependency");
});
await module.evaluate();

function flushFrames() {
  while (frames.length > 0) frames.shift()();
}

async function settleUntil(predicate, label) {
  for (let attempt = 0; attempt < 40; attempt += 1) {
    await Promise.resolve();
    await new Promise((resolve) => setImmediate(resolve));
    if (predicate()) {
      flushFrames();
      return;
    }
  }
  throw new Error(`DOM state did not settle: ${label}`);
}

function selectionText() {
  return elements.get("segments-selection-state").textContent;
}

function selectSource(file) {
  const input = elements.get("segments-file");
  input.files = [file];
  input.value = file.name;
  input.dispatch("change");
}

function waitForHeldPrepare(marker) {
  heldMarker = marker;
  return new Promise((resolve) => {
    signalHeldPrepareStarted = resolve;
  });
}

function releasePrepare() {
  const release = releaseHeldPrepare;
  releaseHeldPrepare = undefined;
  heldMarker = undefined;
  assert.equal(typeof release, "function");
  release();
}

selectSource(fileFor("A.json", "A"));
await settleUntil(
  () => elements.get("segments").children.length === 2,
  "initial A",
);
assert.match(selectionText(), /当前：A\.json/);

const audio = elements.get("player");
elements.get("audio-file").files = [{name: "synthetic.wav"}];
elements.get("audio-file").dispatch("change");
audio.dispatch("loadedmetadata");

const correctionFile = {
  name: "A.corrected.json",
  arrayBuffer: async () => encoder.encode("{}").buffer,
};
const confirmBeforeResumeDuringCandidate = confirmCalls;
const resumeCandidateStarted = waitForHeldPrepare("B");
selectSource(fileFor("B-while-resume-pending.json", "B"));
await resumeCandidateStarted;
elements.get("resume-file").files = [correctionFile];
elements.get("resume-file").dispatch("change");
await settleUntil(
  () => elements.get("resume-file-status").textContent === "A.corrected.json",
  "resume A",
);
releasePrepare();
await settleUntil(
  () => selectionText().includes("当前会话已变化"),
  "resume invalidates pending candidate",
);
assert.equal(confirmCalls, confirmBeforeResumeDuringCandidate);
assert.match(selectionText(), /当前：A\.json/);
assert.equal(
  elements.get("segments").children[0].children[1].value,
  "A resumed",
);
const aTextarea = elements.get("segments").children[0].children[1];
aTextarea.value = "A edited";
aTextarea.oninput();

confirmAnswer = false;
const confirmBeforeCancel = confirmCalls;
selectSource(fileFor("B.json", "B"));
await settleUntil(
  () => selectionText().includes("已取消"),
  "cancel candidate B",
);
assert.equal(confirmCalls, confirmBeforeCancel + 1);
assert.match(selectionText(), /当前：A\.json/);
assert.equal(aTextarea.value, "A edited");
assert.equal(
  elements.get("resume-file-status").textContent,
  "A.corrected.json",
);
assert.equal(elements.get("segments-file").value, "");

elements.get("download-corrected").dispatch("click");
await settleUntil(() => exportBodies.length === 1, "A export binding");
assert.equal(
  exportBodies[0].sourceBase64,
  Buffer.from(bytesFor("A")).toString("base64"),
);
assert.equal(
  exportBodies[0].corrections.corrections[0].correctedText,
  "A edited",
);

failMarkers.add("C");
selectSource(fileFor("C.json", "C"));
await settleUntil(
  () => selectionText().includes("无法载入"),
  "failed candidate C",
);
assert.match(selectionText(), /当前：A\.json/);
assert.equal(aTextarea.value, "A edited");
assert.equal(
  elements.get("resume-file-status").textContent,
  "A.corrected.json",
);

failMarkers.delete("C");
confirmAnswer = true;
selectSource(fileFor("C.json", "C"));
await settleUntil(
  () => elements.get("review-state").textContent.includes("SHA cccccccccccc"),
  "reselect C",
);
assert.match(selectionText(), /当前：C\.json/);
assert.equal(
  elements.get("resume-file-status").textContent,
  "尚未载入校正稿",
);

const cTextarea = elements.get("segments").children[0].children[1];
cTextarea.value = "C edited";
cTextarea.oninput();
const confirmsBeforeSameBytes = confirmCalls;
selectSource(fileFor("renamed-C.json", "C"));
await settleUntil(
  () => selectionText().includes("与当前字节相同"),
  "same bytes",
);
assert.equal(confirmCalls, confirmsBeforeSameBytes);
assert.equal(cTextarea.value, "C edited");
assert.match(selectionText(), /当前：C\.json/);

confirmAnswer = true;
selectSource(fileFor(
  "C.json",
  "D",
  {size: bytesFor("C").byteLength, lastModified: 123},
));
await settleUntil(
  () => elements.get("review-state").textContent.includes("SHA dddddddddddd"),
  "same metadata different bytes",
);
assert.match(selectionText(), /当前：C\.json/);
const dTextarea = elements.get("segments").children[0].children[1];
dTextarea.value = "D edited before wait";
dTextarea.oninput();

confirmAnswer = false;
const heldStarted = waitForHeldPrepare("E");
const confirmsBeforeEditDuringWait = confirmCalls;
selectSource(fileFor("E.json", "E"));
await heldStarted;
dTextarea.value = "D edited during wait";
dTextarea.oninput();
elements.get("download-corrected").dispatch("click");
await settleUntil(() => exportBodies.length === 2, "pending candidate export");
assert.equal(
  exportBodies[1].corrections.corrections[0].correctedText,
  "D edited during wait",
);
dTextarea.value = "D edited after pending export";
dTextarea.oninput();
releasePrepare();
await settleUntil(
  () => selectionText().includes("当前会话已变化"),
  "edit invalidates pending candidate",
);
assert.equal(confirmCalls, confirmsBeforeEditDuringWait);
assert.match(selectionText(), /当前：C\.json/);
assert.equal(dTextarea.value, "D edited after pending export");
elements.get("download-corrected").dispatch("click");
await settleUntil(
  () => exportBodies.length === 3,
  "old session export after candidate invalidation",
);
assert.equal(
  exportBodies[2].corrections.corrections[0].correctedText,
  "D edited after pending export",
);

confirmAnswer = true;
selectSource(fileFor("E.json", "E"));
await settleUntil(
  () => elements.get("review-state").textContent.includes("SHA eeeeeeeeeeee"),
  "reselect E",
);
assert.match(selectionText(), /当前：E\.json/);

const staleStarted = waitForHeldPrepare("G");
selectSource(fileFor("G.json", "G"));
await staleStarted;
selectSource(fileFor("H.json", "H"));
await settleUntil(
  () => elements.get("review-state").textContent.includes("SHA hhhhhhhhhhhh"),
  "current H",
);
releasePrepare();
await new Promise((resolve) => setImmediate(resolve));
await new Promise((resolve) => setImmediate(resolve));
assert.match(selectionText(), /当前：H\.json/);
assert.doesNotMatch(selectionText(), /候选：(?:E|G)\.json/);
assert.match(elements.get("review-state").textContent, /SHA hhhhhhhhhhhh/);

elements.get("segments-file").files = [];
elements.get("segments-file").dispatch("change");
assert.match(selectionText(), /当前：H\.json/);
assert.equal(
  elements.get("segments").children[0].children[1].value,
  "H original",
);

const unloadStarted = waitForHeldPrepare("I");
selectSource(fileFor("I.json", "I"));
await unloadStarted;
assert.equal(windowListeners.has("beforeunload"), false);
assert.match(selectionText(), /候选：I\.json/);
windowListeners.get("pagehide")({persisted: false});
releasePrepare();
await new Promise((resolve) => setImmediate(resolve));
await new Promise((resolve) => setImmediate(resolve));
assert.match(selectionText(), /当前：H\.json/);
assert.doesNotMatch(selectionText(), /候选：I\.json/);
assert.equal(
  elements.get("segments").children[0].children[1].value,
  "H original",
);

console.log(JSON.stringify({
  status: "Passed",
  successfulResumeInvalidatesPendingCandidateWithoutConfirmation: true,
  cancelPreservesCurrentSourceDraftResumeAndExport: true,
  invalidCandidatePreservesCurrentSource: true,
  failedCandidateCanBeReselected: true,
  exactBytesReuseDoesNotReplaceDraft: true,
  identicalMetadataDifferentBytesAreVerified: true,
  pendingCandidateDoesNotInvalidateCurrentExport: true,
  editDuringCandidateWaitPreservesCurrentDraft: true,
  staleCandidateCannotReplaceNewerSource: true,
  emptyPickerKeepsCurrentSource: true,
  beforeUnloadWithoutDirtyDraftDoesNotInvalidatePendingCandidate: true,
  pageHideInvalidatesPendingCandidate: true,
}));
