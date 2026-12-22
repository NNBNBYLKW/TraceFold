import assert from "node:assert/strict";
import { promises as fs } from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import * as reviewCore from "../web/review-core.js";

const here = path.dirname(fileURLToPath(import.meta.url));
const sourcePath = path.resolve(here, "../web/review.js");
let source = await fs.readFile(sourcePath, "utf8");
source = source.replace(
  /import \{[\s\S]*?\} from "\/review-core\.js";/,
  "const {buildPlaybackSegmentIndex,bytesToBase64,cancelDeferredAudioSeek,captureExportSnapshot,createGenerationGate,findKeywordMatches,hashFileSha256,locatePlaybackSegment,playbackSegmentIsEmpty,playbackSegmentText,safeDownloadStem,selectKeywordMatch,seekAudioToSegment}=globalThis.__reviewCore;",
);

class FakeElement {
  constructor(id = "") {
    this.id = id;
    this.value = "";
    this.textContent = "";
    this.dataset = {};
    this.disabled = false;
    this.files = [];
    this.children = [];
    this.listeners = new Map();
    this.attributes = new Map();
    this.className = "";
    this.readyState = 1;
    this.paused = true;
    this.ended = false;
    this._currentTime = 0;
    this.currentTimeWrites = 0;
    this.duration = 10;
    this.src = "";
    this.playCalls = 0;
    this.pauseCalls = 0;
    this.pendingPlays = [];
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
    for (const entry of [...(this.listeners.get(name) ?? [])]) {
      entry.listener();
      if (entry.once) this.removeEventListener(name, entry.listener);
    }
  }

  append(...values) {
    this.children.push(...values);
  }

  replaceChildren(...values) {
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

  get currentSrc() {
    return this.src;
  }

  load() {
    this.ended = false;
    this.paused = true;
  }
  click() {}
  focus() {}
  scrollIntoView() {}

  play() {
    this.playCalls += 1;
    this.paused = false;
    this.ended = false;
    let resolve;
    let reject;
    const promise = new Promise((accept, decline) => {
      resolve = accept;
      reject = decline;
    });
    this.pendingPlays.push({promise, resolve, reject});
    return promise;
  }

  pause() {
    this.pauseCalls += 1;
    this.paused = true;
  }
}

const ids = [
  "status", "segments", "review-state", "audio-file", "segments-file",
  "segments-selection-state", "segments-pick", "resume-file",
  "resume-pick", "resume-file-status", "player", "audio-state",
  "current-segment", "locate-current", "locate-current-state",
  "segment-preview-state", "format",
  "download-corrected", "download-export", "review-id", "keyword-query",
  "keyword-state", "keyword-previous", "keyword-next",
];
const elements = new Map(ids.map((id) => [id, new FakeElement(id)]));
elements.get("segment-preview-state").textContent =
  "“仅试听本段”会从段首开始并到段尾暂停。";
const windowListeners = new Map();
const document = {
  getElementById: (id) => elements.get(id),
  createElement: (tag) => new FakeElement(tag),
};
const frames = [];
const templates = [
  {
    sourceSha256: "a".repeat(64),
    corrections: [
      {
        segmentIndex: 0,
        expectedStartMs: 1000,
        expectedEndMs: 2000,
        expectedText: "first",
        correctedText: "first draft",
      },
      {
        segmentIndex: 1,
        expectedStartMs: 2500,
        expectedEndMs: 4000,
        expectedText: "second",
        correctedText: "second draft",
      },
    ],
  },
  {
    sourceSha256: "b".repeat(64),
    corrections: [
      {
        segmentIndex: 0,
        expectedStartMs: 5000,
        expectedEndMs: 6000,
        expectedText: "replacement",
        correctedText: "replacement draft",
      },
    ],
  },
];
let prepareCalls = 0;
let exportCalls = 0;
let objectUrlCalls = 0;
const response = (value, status = 200) => ({
  ok: status >= 200 && status < 300,
  status,
  json: async () => value,
});
const fetch = async (url) => {
  if (url === "/api/health") {
    return response({reviewId: "preview-dom"});
  }
  if (url === "/api/prepare") {
    const template = templates[Math.min(prepareCalls, templates.length - 1)];
    prepareCalls += 1;
    return response({
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: template.sourceSha256,
      normalizedSegmentJsonSha256: null,
      translationStatus: null,
      sourceSha256: template.sourceSha256,
      template: structuredClone(template),
    });
  }
  if (url === "/api/export") {
    exportCalls += 1;
    throw new Error("Preview must not export.");
  }
  throw new Error(`Unexpected fetch: ${url}`);
};
const context = vm.createContext({
  __reviewCore: reviewCore,
  structuredClone,
  console,
  document,
  fetch,
  TextEncoder,
  requestAnimationFrame: (callback) => {
    frames.push(callback);
    return frames.length;
  },
  URL: {
    createObjectURL: () => {
      objectUrlCalls += 1;
      return `blob:preview-${objectUrlCalls}`;
    },
    revokeObjectURL: () => {},
  },
  Blob: class {},
  btoa: (value) => Buffer.from(value, "binary").toString("base64"),
  setTimeout,
  window: {
    addEventListener: (name, listener) => windowListeners.set(name, listener),
    removeEventListener: (name, listener) => {
      if (windowListeners.get(name) === listener) {
        windowListeners.delete(name);
      }
    },
    confirm: () => true,
  },
});
const module = new vm.SourceTextModule(source, {context, identifier: sourcePath});
await module.link(() => {
  throw new Error("Unexpected module dependency");
});
await module.evaluate();

async function settle() {
  for (let attempt = 0; attempt < 12; attempt += 1) {
    await Promise.resolve();
    await new Promise((resolve) => setImmediate(resolve));
  }
  while (frames.length > 0) frames.shift()();
}

async function loadSource(name) {
  elements.get("segments-file").files = [{
    name,
    arrayBuffer: async () => new TextEncoder().encode(
      JSON.stringify({fixture: name}),
    ).buffer,
  }];
  elements.get("segments-file").dispatch("change");
  await settle();
}

function previewButton(segmentIndex) {
  return elements.get("segments")
    .children[segmentIndex]
    .children[0]
    .children[4];
}

await settle();
await loadSource("preview-a.json");
const audio = elements.get("player");
audio.readyState = 1;
elements.get("audio-file").files = [{name: "preview.wav"}];
elements.get("audio-file").dispatch("change");
const firstDraft = elements.get("segments").children[0].children[1].value;
const secondDraft = elements.get("segments").children[1].children[1].value;

previewButton(0).onclick();
await settle();
assert.equal(audio.currentTime, 1);
assert.equal(audio.playCalls, 1);
assert.equal(previewButton(0).textContent, "停止试听");
assert.equal(
  elements.get("segment-preview-state").dataset.state,
  "playing",
);
assert.equal(elements.get("segments").children[0].children[1].value, firstDraft);
assert.equal(elements.get("segments").children[1].children[1].value, secondDraft);

audio.currentTime = 2.01;
audio.dispatch("timeupdate");
audio.dispatch("pause");
await settle();
assert.equal(audio.pauseCalls, 1);
assert.equal(previewButton(0).textContent, "仅试听本段");
assert.equal(
  elements.get("segment-preview-state").dataset.state,
  "completed",
);
audio.pendingPlays[0].resolve();
await settle();
assert.equal(
  elements.get("segment-preview-state").dataset.state,
  "completed",
);

previewButton(0).onclick();
await settle();
previewButton(0).onclick();
audio.dispatch("pause");
await settle();
assert.equal(audio.pauseCalls, 2);
assert.match(elements.get("segment-preview-state").textContent, /已停止/);
audio.pendingPlays[1].resolve();
await settle();
assert.match(elements.get("segment-preview-state").textContent, /已停止/);

previewButton(0).onclick();
await settle();
previewButton(1).onclick();
await settle();
assert.equal(audio.currentTime, 2.5);
assert.equal(previewButton(0).textContent, "仅试听本段");
assert.equal(previewButton(1).textContent, "停止试听");
audio.pendingPlays[2].reject(new Error("stale first preview"));
await settle();
assert.equal(previewButton(1).textContent, "停止试听");
assert.equal(
  elements.get("segment-preview-state").dataset.state,
  "playing",
);
audio.ended = false;
audio.paused = false;
audio.dispatch("ended");
audio.readyState = 0;
audio.dispatch("emptied");
audio.dispatch("pause");
audio.readyState = 1;
audio.currentTime = 2.5;
audio.dispatch("timeupdate");
await settle();
assert.equal(previewButton(1).textContent, "停止试听");
assert.equal(
  elements.get("segment-preview-state").dataset.state,
  "playing",
);

audio.currentTime = 8;
audio.dispatch("seeking");
audio.dispatch("pause");
await settle();
assert.equal(previewButton(1).textContent, "仅试听本段");
assert.match(elements.get("segment-preview-state").textContent, /手动跳转/);
audio.pendingPlays[3].reject(new Error("stale after manual seek"));
await settle();
assert.match(elements.get("segment-preview-state").textContent, /手动跳转/);

previewButton(0).onclick();
await settle();
audio.duration = 1;
const playCallsBeforeUnavailableReplacement = audio.playCalls;
const pauseCallsBeforeUnavailableReplacement = audio.pauseCalls;
previewButton(1).onclick();
await settle();
assert.equal(audio.playCalls, playCallsBeforeUnavailableReplacement);
assert.equal(
  audio.pauseCalls,
  pauseCallsBeforeUnavailableReplacement + 1,
);
assert.equal(previewButton(0).textContent, "仅试听本段");
assert.equal(previewButton(1).textContent, "仅试听本段");
assert.match(
  elements.get("segment-preview-state").textContent,
  /第 2 段起点前或起点处已结束/,
);
audio.pendingPlays[4].reject(new Error("stale after unavailable target"));
await settle();
assert.match(
  elements.get("segment-preview-state").textContent,
  /起点前或起点处已结束/,
);

audio.duration = 1.5;
previewButton(0).onclick();
await settle();
assert.equal(previewButton(0).textContent, "停止试听");
assert.match(
  elements.get("segment-preview-state").textContent,
  /媒体实际结束/,
);
audio.currentTime = 1.5;
audio.ended = true;
audio.paused = true;
audio.dispatch("ended");
await settle();
assert.match(
  elements.get("segment-preview-state").textContent,
  /目标结束前已自然结束.*未到字幕段尾/,
);
assert.equal(previewButton(0).textContent, "仅试听本段");
audio.pendingPlays[5].resolve();
await settle();
assert.doesNotMatch(
  elements.get("segment-preview-state").textContent,
  /已在段尾暂停/,
);

const playCallsBeforeTooShortStart = audio.playCalls;
audio.duration = 2.5;
previewButton(1).onclick();
await settle();
assert.equal(audio.playCalls, playCallsBeforeTooShortStart);
assert.equal(previewButton(1).textContent, "仅试听本段");
assert.match(
  elements.get("segment-preview-state").textContent,
  /第 2 段起点前或起点处已结束/,
);
assert.equal(
  elements.get("segment-preview-state").dataset.state,
  "unavailable",
);
audio.duration = 10;

previewButton(1).onclick();
await settle();
elements.get("audio-file").files = [{name: "preview-two.wav"}];
elements.get("audio-file").dispatch("change");
audio.dispatch("pause");
await settle();
assert.equal(previewButton(1).textContent, "仅试听本段");
assert.match(elements.get("segment-preview-state").textContent, /音频已更换/);
audio.pendingPlays[6].resolve();
await settle();
assert.match(elements.get("segment-preview-state").textContent, /音频已更换/);

previewButton(1).onclick();
await settle();
audio.ended = false;
audio.paused = false;
audio.readyState = 1;
audio.dispatch("ended");
audio.dispatch("emptied");
audio.dispatch("pause");
await settle();
assert.equal(previewButton(1).textContent, "停止试听");
assert.equal(
  elements.get("segment-preview-state").dataset.state,
  "playing",
);
await loadSource("preview-b.json");
audio.dispatch("pause");
assert.equal(elements.get("segments").children.length, 1);
assert.equal(previewButton(0).textContent, "仅试听本段");
assert.match(elements.get("segment-preview-state").textContent, /分段来源已更换/);
assert.equal(
  elements.get("segments").children[0].children[1].value,
  "replacement draft",
);
audio.pendingPlays[7].reject(new Error("stale after source switch"));
await settle();
assert.match(elements.get("segment-preview-state").textContent, /分段来源已更换/);

previewButton(0).onclick();
await settle();
assert.equal(previewButton(0).textContent, "停止试听");
windowListeners.get("pagehide")({persisted: false});
await settle();
assert.equal(previewButton(0).textContent, "仅试听本段");
assert.equal(exportCalls, 0);

console.log(JSON.stringify({
  status: "Passed",
  explicitOnly: true,
  endBoundaryPause: true,
  manualStop: true,
  replacementIsolation: true,
  manualSeekCancellation: true,
  audioChangeCancellation: true,
  sourceChangeCancellation: true,
  queuedStaleMediaEventsIsolated: true,
  unavailableReplacementStopsOwnedPreview: true,
  audioShorterThanSubtitleStart: true,
  segmentStartEqualsMediaEnd: true,
  mediaEndBeforeSubtitleEndReported: true,
  closeCancellation: true,
  draftMutation: 0,
  exportCommands: exportCalls,
}));
