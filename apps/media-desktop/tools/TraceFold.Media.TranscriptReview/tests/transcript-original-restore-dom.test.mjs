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
  constructor(id = "", tagName = "") {
    this.id = id;
    this.tagName = tagName;
    this._value = "";
    this.valueWrites = 0;
    this.textContent = "";
    this.dataset = {};
    this.disabled = false;
    this.hidden = false;
    this.files = [];
    this.children = [];
    this.listeners = new Map();
    this.attributes = new Map();
    this.className = "";
    this.readyState = 1;
    this._currentTime = 0;
    this.currentTimeWrites = 0;
    this.duration = 10;
    this.replaceChildrenCalls = 0;
    this.playCalls = 0;
    this.pauseCalls = 0;
    this.focusCalls = 0;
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
  get value() {
    return this._value;
  }
  set value(value) {
    this.valueWrites += 1;
    this._value = value;
  }
  set currentTime(value) {
    this.currentTimeWrites += 1;
    this._currentTime = value;
  }
  load() {}
  click() {}
  play() {
    this.playCalls += 1;
  }
  pause() {
    this.pauseCalls += 1;
  }
  focus() {
    this.focusCalls += 1;
  }
  setSelectionRange() {}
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
  "segments-selection-state", "segments-pick", "resume-file", "resume-pick",
  "resume-file-status", "player", "audio-state", "current-segment",
  "locate-current", "locate-current-state",
  "format", "download-corrected", "download-export", "review-id",
  "keyword-query", "keyword-state", "keyword-previous", "keyword-next",
];
const elements = new Map(ids.map((id) => [id, new FakeElement(id)]));
const document = {
  getElementById: (id) => elements.get(id),
  createElement: (tag) => new FakeElement("", tag),
  createTextNode: (text) => ({textContent: text}),
};
const windowListeners = new Map();
const frames = [];
const encoder = new TextEncoder();
const decoder = new TextDecoder();
let confirmResult = true;
let confirmCalls = 0;
let prepareCall = 0;
const exportBodies = [];

const originalTemplate = {
  sourceSha256: "a".repeat(64),
  corrections: [
    {
      segmentIndex: 0,
      expectedStartMs: 0,
      expectedEndMs: 1000,
      expectedText: "原文第一行\n原文第二行",
      correctedText: "原文第一行\n原文第二行",
    },
    {
      segmentIndex: 1,
      expectedStartMs: 1000,
      expectedEndMs: 2000,
      expectedText: "另一段原文",
      correctedText: "另一段已有编辑",
    },
    {
      segmentIndex: 2,
      expectedStartMs: 3000,
      expectedEndMs: 4000,
      expectedText: "",
      correctedText: "空原文已有文字",
    },
  ],
};
const replacementTemplate = {
  sourceSha256: "b".repeat(64),
  corrections: [
    {
      segmentIndex: 0,
      expectedStartMs: 0,
      expectedEndMs: 1000,
      expectedText: "新来源原文",
      correctedText: "新来源原文",
    },
  ],
};
const resumedTemplate = {
  sourceSha256: "a".repeat(64),
  corrections: [
    {
      segmentIndex: 0,
      expectedStartMs: 0,
      expectedEndMs: 1000,
      expectedText: "原文第一行\n原文第二行",
      correctedText: "续校第一段",
    },
    {
      segmentIndex: 1,
      expectedStartMs: 1000,
      expectedEndMs: 2000,
      expectedText: "另一段原文",
      correctedText: "续校第二段",
    },
    {
      segmentIndex: 2,
      expectedStartMs: 3000,
      expectedEndMs: 4000,
      expectedText: "",
      correctedText: "",
    },
  ],
};

function fileFor(name, marker) {
  return {
    name,
    arrayBuffer: async () => encoder.encode(
      JSON.stringify({fixture: marker}),
    ).buffer,
  };
}

function response(value, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => value,
  };
}

const fetch = async (url, options = {}) => {
  if (url === "/api/health") return response({reviewId: "restore-test"});
  if (url === "/api/prepare") {
    prepareCall += 1;
    const template = prepareCall === 1
      ? originalTemplate
      : replacementTemplate;
    return response({
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: template.sourceSha256,
      normalizedSegmentJsonSha256: null,
      sourceSha256: template.sourceSha256,
      template: structuredClone(template),
    });
  }
  if (url === "/api/resume") {
    return response({
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: "a".repeat(64),
      normalizedSegmentJsonSha256: null,
      sourceSha256: "a".repeat(64),
      correctionsApplied: 2,
      template: structuredClone(resumedTemplate),
    });
  }
  if (url === "/api/export") {
    exportBodies.push(JSON.parse(options.body));
    return response({
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: "a".repeat(64),
      normalizedSegmentJsonSha256: null,
      sourceSha256: "a".repeat(64),
      correctedJson: "{}\n",
      exportedText: "exported\n",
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
    createObjectURL: () => "blob:restore-test",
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
      return confirmResult;
    },
  },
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

function segment(index) {
  return elements.get("segments").children[index];
}

const audio = elements.get("player");
elements.get("audio-file").files = [{name: "synthetic.wav"}];
elements.get("audio-file").dispatch("change");
audio.dispatch("loadedmetadata");
elements.get("segments-file").files = [fileFor("segments-a.json", "A")];
elements.get("segments-file").dispatch("change");
await settleUntil(
  () => elements.get("segments").children.length === 3,
  "source A",
);

const firstCard = segment(0);
const firstTextarea = firstCard.children[1];
const firstHeader = firstCard.children[0];
const firstOriginalToggle = firstHeader.children[1];
const firstRestore = firstHeader.children[2];
const firstUndoRestore = firstHeader.children[3];
const firstOriginalPanel = firstCard.children[2];
assert.equal(firstRestore.disabled, true);
assert.equal(firstUndoRestore.hidden, true);
assert.equal(firstOriginalPanel.hidden, true);
assert.equal(firstOriginalPanel.children[0].textContent, "原文第一行\n原文第二行");
assert.equal(firstOriginalPanel.children[1].hidden, true);

const statusBeforeView = elements.get("status").textContent;
const replaceBeforeView = elements.get("segments").replaceChildrenCalls;
const writesBeforeView = audio.currentTimeWrites;
firstOriginalToggle.onclick();
assert.equal(firstOriginalPanel.hidden, false);
assert.equal(firstOriginalToggle.attributes.get("aria-expanded"), "true");
assert.equal(elements.get("status").textContent, statusBeforeView);
assert.equal(elements.get("segments").replaceChildrenCalls, replaceBeforeView);
assert.equal(audio.currentTimeWrites, writesBeforeView);
firstOriginalToggle.onclick();
assert.equal(firstOriginalPanel.hidden, true);

const secondCard = segment(1);
const secondTextarea = secondCard.children[1];
secondTextarea.value = "另一段保留编辑";
secondTextarea.oninput();
firstTextarea.value = "待恢复的第一段";
const writesBeforeInputHandler = firstTextarea.valueWrites;
firstTextarea.oninput();
assert.equal(firstTextarea.valueWrites, writesBeforeInputHandler);
assert.equal(firstRestore.disabled, false);
elements.get("keyword-query").value = "待恢复";
elements.get("keyword-next").dispatch("click");
assert.match(elements.get("keyword-state").textContent, /匹配 1\/1/);
const confirmsBeforeCancel = confirmCalls;
confirmResult = false;
firstRestore.onclick();
assert.equal(confirmCalls, confirmsBeforeCancel + 1);
assert.equal(firstTextarea.value, "待恢复的第一段");
assert.match(elements.get("status").textContent, /已取消恢复/);
assert.match(elements.get("keyword-state").textContent, /匹配 1\/1/);

const replaceBeforeRestore = elements.get("segments").replaceChildrenCalls;
const writesBeforeRestore = audio.currentTimeWrites;
const focusBeforeRestore = firstTextarea.focusCalls;
confirmResult = true;
firstRestore.onclick();
assert.equal(firstTextarea.value, "原文第一行\n原文第二行");
assert.equal(firstRestore.disabled, true);
assert.equal(elements.get("segments").replaceChildrenCalls, replaceBeforeRestore);
assert.match(elements.get("status").textContent, /尚未导出/);
assert.match(elements.get("keyword-state").textContent, /旧关键词命中已清除/);
assert.equal(audio.currentTimeWrites, writesBeforeRestore);
assert.equal(audio.playCalls, 0);
assert.equal(audio.pauseCalls, 0);
assert.equal(firstTextarea.focusCalls, focusBeforeRestore + 1);
assert.equal(secondTextarea.value, "另一段保留编辑");
assert.equal(firstUndoRestore.hidden, false);
firstUndoRestore.onclick();
assert.equal(firstTextarea.value, "待恢复的第一段");
assert.match(elements.get("status").textContent, /已撤销.*原文恢复/);
assert.equal(firstUndoRestore.hidden, true);
assert.equal(secondTextarea.value, "另一段保留编辑");
firstRestore.onclick();
assert.equal(firstTextarea.value, "原文第一行\n原文第二行");
assert.equal(firstUndoRestore.hidden, false);

const emptyCard = segment(2);
const emptyTextarea = emptyCard.children[1];
const emptyHeader = emptyCard.children[0];
const emptyToggle = emptyHeader.children[1];
const emptyRestore = emptyHeader.children[2];
const emptyUndoRestore = emptyHeader.children[3];
const emptyPanel = emptyCard.children[2];
emptyTextarea.value = "临时写入空原文段";
emptyTextarea.oninput();
assert.equal(emptyRestore.disabled, false);
emptyToggle.onclick();
assert.equal(emptyPanel.children[0].textContent, "");
assert.equal(emptyPanel.children[1].hidden, false);
emptyRestore.onclick();
assert.equal(emptyTextarea.value, "");
assert.equal(emptyRestore.disabled, true);
assert.equal(emptyUndoRestore.hidden, false);

elements.get("download-corrected").dispatch("click");
await settleUntil(() => exportBodies.length === 1, "restored export");
assert.deepEqual(
  exportBodies[0].corrections.corrections.map((item) => ({
    start: item.expectedStartMs,
    end: item.expectedEndMs,
    text: item.correctedText,
  })),
  [
    {start: 0, end: 1000, text: "原文第一行\n原文第二行"},
    {start: 1000, end: 2000, text: "另一段保留编辑"},
    {start: 3000, end: 4000, text: ""},
  ],
);

firstTextarea.value = "A snapshot";
firstTextarea.oninput();
secondTextarea.value = "B snapshot";
secondTextarea.oninput();
elements.get("download-corrected").dispatch("click");
await settleUntil(
  () => exportBodies.length === 2
    && elements.get("status").textContent.includes("已发起下载校正 JSON"),
  "mixed snapshot export",
);
assert.equal(windowListeners.has("beforeunload"), false);

firstTextarea.value = "原文第一行\n原文第二行";
firstTextarea.oninput();
assert.equal(windowListeners.has("beforeunload"), true);

secondTextarea.value = "另一段原文";
secondTextarea.oninput();
assert.equal(windowListeners.has("beforeunload"), false);

confirmResult = true;
elements.get("resume-file").files = [fileFor("resume.corrected.json", "resume")];
elements.get("resume-file").dispatch("change");
await settleUntil(
  () => segment(0).children[1].value === "续校第一段",
  "resume corrections",
);
const resumedRestore = segment(0).children[0].children[2];
assert.equal(resumedRestore.disabled, false);
resumedRestore.onclick();
assert.equal(segment(0).children[1].value, "原文第一行\n原文第二行");

const staleRestoreButton = segment(0).children[0].children[2];
const staleOriginalToggle = segment(0).children[0].children[1];
const staleSeekButton = segment(0).children[0].children[0];
audio.readyState = 0;
const writesBeforeDeferredSeek = audio.currentTimeWrites;
staleSeekButton.onclick();
elements.get("segments-file").files = [fileFor("segments-b.json", "B")];
confirmResult = true;
elements.get("segments-file").dispatch("change");
await settleUntil(
  () => segment(0).children[1].value === "新来源原文",
  "replacement source",
);
const confirmsBeforeStale = confirmCalls;
staleOriginalToggle.onclick();
staleRestoreButton.onclick();
assert.equal(confirmCalls, confirmsBeforeStale);
assert.equal(segment(0).children[1].value, "新来源原文");
assert.equal(segment(0).children[2].hidden, true);
audio.dispatch("loadedmetadata");
assert.equal(audio.currentTimeWrites, writesBeforeDeferredSeek);
segment(0).children[0].children[0].onclick();
audio.dispatch("loadedmetadata");
assert.equal(audio.currentTimeWrites, writesBeforeDeferredSeek + 1);

console.log(JSON.stringify({
  status: "Passed",
  originalViewReadOnlyAndToggleable: true,
  cancelRestoreWritesNothing: true,
  restoreUsesVerifiedExpectedText: true,
  restoreCanBeUndone: true,
  emptyOriginalHasExplicitMessage: true,
  otherSegmentAndTimingUnchanged: true,
  mixedBaselineAndOriginalSegmentsRemainProtected: true,
  allSegmentsRestoredToOriginalClearsExitGuard: true,
  restoredExportUsesCurrentContent: true,
  resumeUsesOriginalText: true,
  staleCardsCannotMutateNewSource: true,
  staleDeferredSeekRequiresCurrentCard: true,
  cardRebuildsDuringRestore: 0,
  staleDeferredSeekWrites: 0,
  deliberateNewCardDeferredSeekWrites: 1,
  automaticPlaybackCalls: 0,
}));
