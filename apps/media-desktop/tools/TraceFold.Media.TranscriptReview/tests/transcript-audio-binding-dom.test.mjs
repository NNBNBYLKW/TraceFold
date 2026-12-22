import assert from "node:assert/strict";
import { createHash } from "node:crypto";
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
    this.src = "";
    this.controls = true;
    this.paused = true;
    this.playCalls = 0;
    this.pauseCalls = 0;
    this.loadCalls = 0;
    this.clickCalls = 0;
  }
  addEventListener(name, listener, options = {}) {
    const values = this.listeners.get(name) ?? [];
    values.push({listener, once: options.once === true});
    this.listeners.set(name, values);
  }
  removeEventListener(name, listener) {
    const values = this.listeners.get(name) ?? [];
    this.listeners.set(
      name,
      values.filter((entry) => entry.listener !== listener),
    );
  }
  dispatch(name, event = {}) {
    const values = [...(this.listeners.get(name) ?? [])];
    for (const entry of values) {
      entry.listener(event);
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
  load() {
    this.loadCalls += 1;
  }
  play() {
    this.playCalls += 1;
    this.paused = false;
    return Promise.resolve();
  }
  pause() {
    this.pauseCalls += 1;
    this.paused = true;
  }
  click() {
    this.clickCalls += 1;
  }
  focus() {}
  scrollIntoView() {}
  setSelectionRange() {}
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
  get currentSrc() {
    return this.src;
  }
  get currentTime() {
    return this._currentTime;
  }
  set currentTime(value) {
    this.currentTimeWrites += 1;
    this._currentTime = value;
  }
}

class BytesFile {
  constructor(name, bytes) {
    this.name = name;
    this.bytes = Uint8Array.from(bytes);
    this.size = this.bytes.length;
    this.sliceCalls = 0;
  }
  async arrayBuffer() {
    return this.bytes.slice().buffer;
  }
  slice(start, end) {
    this.sliceCalls += 1;
    return {
      arrayBuffer: async () => this.bytes.slice(start, end).buffer,
    };
  }
}

class SlowBytesFile extends BytesFile {
  constructor(name, bytes) {
    super(name, bytes);
    this.gate = new Promise((resolve) => {
      this.release = resolve;
    });
  }
  slice(start, end) {
    this.sliceCalls += 1;
    return {
      arrayBuffer: async () => {
        await this.gate;
        return this.bytes.slice(start, end).buffer;
      },
    };
  }
}

const ids = [
  "status", "segments", "review-state", "audio-file", "segments-file",
  "segments-selection-state", "segments-pick", "resume-file",
  "resume-pick", "resume-file-status", "player", "audio-state",
  "current-segment", "locate-current", "locate-current-state",
  "segment-preview-state", "format", "download-corrected",
  "download-export", "review-id", "keyword-query", "keyword-state",
  "keyword-previous", "keyword-next",
];
const elements = new Map(
  ids.map((id) => [id, new FakeElement(id)]),
);
const frames = [];
const windowListeners = new Map();
let confirmAnswer = true;
let prepareCall = 0;

const template = {
  sourceSha256: "a".repeat(64),
  corrections: [
    {
      segmentIndex: 0,
      expectedStartMs: 0,
      expectedEndMs: 1_000,
      expectedText: "original",
      correctedText: "original",
    },
  ],
};
const secondTemplate = {
  sourceSha256: "b".repeat(64),
  corrections: [
    {
      segmentIndex: 0,
      expectedStartMs: 0,
      expectedEndMs: 1_000,
      expectedText: "second",
      correctedText: "second",
    },
  ],
};

const correctBytes = new TextEncoder().encode("GOOD");
const wrongBytes = new TextEncoder().encode("BAD!");
const expectedSha256 = createHash("sha256")
  .update(correctBytes)
  .digest("hex");
const mergedBinding = {
  lengthBytes: correctBytes.length,
  sha256: expectedSha256,
  durationMs: 30_000,
  durationEvidence: "operator-declared",
};

const response = (value, status = 200) => ({
  ok: status >= 200 && status < 300,
  status,
  json: async () => value,
});
const fetch = async (url) => {
  if (url === "/api/health") {
    return response({reviewId: "audio-binding-test"});
  }
  if (url === "/api/prepare") {
    prepareCall += 1;
    const bound = prepareCall === 1;
    const selectedTemplate = bound ? template : secondTemplate;
    return response({
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: (bound ? "c" : "d").repeat(64),
      normalizedSegmentJsonSha256: null,
      translationStatus: null,
      sourceSha256: selectedTemplate.sourceSha256,
      audioBinding: bound ? mergedBinding : null,
      template: structuredClone(selectedTemplate),
    });
  }
  throw new Error(`Unexpected fetch: ${url}`);
};

const context = vm.createContext({
  __reviewCore: reviewCore,
  structuredClone,
  console,
  document: {
    getElementById: (id) => elements.get(id),
    createElement: (tag) => new FakeElement(tag),
  },
  fetch,
  requestAnimationFrame: (callback) => {
    frames.push(callback);
    return frames.length;
  },
  URL: {
    createObjectURL: (file) => `blob:${file.name}`,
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
    confirm: () => confirmAnswer,
  },
});
const module = new vm.SourceTextModule(source, {
  context,
  identifier: sourcePath,
});
await module.link(() => {
  throw new Error("Unexpected module dependency");
});
await module.evaluate();

async function settleUntil(predicate) {
  for (let attempt = 0; attempt < 40; attempt += 1) {
    await Promise.resolve();
    await new Promise((resolve) => setImmediate(resolve));
    while (frames.length > 0) frames.shift()();
    if (predicate()) return;
  }
  throw new Error("DOM state did not settle.");
}

const firstSource = new BytesFile(
  "merged.json",
  new TextEncoder().encode(JSON.stringify({
    schemaVersion: 1,
    segments: [{startMs: 0, endMs: 1_000, text: "original"}],
  })),
);
elements.get("segments-file").files = [firstSource];
elements.get("segments-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "waiting",
);

const player = elements.get("player");
assert.equal(player.controls, false);
assert.match(
  elements.get("audio-state").textContent,
  /请选择对应本地音频/u,
);

const segment = elements.get("segments").children[0];
const header = segment.children[0];
const seekButton = header.children[0];
const previewButton = header.children[4];
const textarea = segment.children[1];
assert.equal(seekButton.disabled, true);
assert.equal(previewButton.disabled, true);

const wrongFile = new BytesFile("same-length-wrong.wav", wrongBytes);
elements.get("audio-file").files = [wrongFile];
elements.get("audio-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "mismatch",
);
assert.equal(wrongFile.sliceCalls, 1);
assert.equal(player.controls, false);
assert.match(
  elements.get("audio-state").textContent,
  new RegExp(`期望 SHA ${expectedSha256.slice(0, 12)}`, "u"),
);

seekButton.onclick();
previewButton.onclick();
assert.equal(player.currentTimeWrites, 0);
assert.equal(player.playCalls, 0);
assert.match(
  elements.get("status").textContent,
  /所选音频与合并稿声明不一致/u,
);
assert.match(
  elements.get("segment-preview-state").textContent,
  /试听和片段跳转已停用/u,
);

textarea.value = "edited while audio is wrong";
textarea.oninput();
assert.equal(elements.get("download-corrected").disabled, false);
assert.match(elements.get("status").textContent, /校对文本已修改/u);

const correctFile = new BytesFile("correct.wav", correctBytes);
elements.get("audio-file").files = [correctFile];
elements.get("audio-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "verified",
);
assert.equal(correctFile.sliceCalls, 1);
assert.equal(player.controls, true);
assert.equal(seekButton.disabled, false);
assert.equal(previewButton.disabled, false);
assert.match(elements.get("audio-state").textContent, /绑定一致/u);
assert.equal(textarea.value, "edited while audio is wrong");

seekButton.onclick();
assert.equal(player.currentTimeWrites, 1);
previewButton.onclick();
assert.equal(player.playCalls, 1);

const cachedSliceCalls = correctFile.sliceCalls;
elements.get("audio-file").files = [correctFile];
elements.get("audio-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "verified",
);
assert.equal(correctFile.sliceCalls, cachedSliceCalls);

const slowForFileSwitch = new SlowBytesFile(
  "slow-file-switch.wav",
  wrongBytes,
);
elements.get("audio-file").files = [slowForFileSwitch];
elements.get("audio-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "verifying",
);
elements.get("audio-file").files = [correctFile];
elements.get("audio-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "verified",
);
slowForFileSwitch.release();
await settleUntil(
  () => elements.get("audio-state").dataset.state === "verified",
);
assert.match(elements.get("audio-state").textContent, /绑定一致/u);

const slowWrong = new SlowBytesFile(
  "slow-source-switch.wav",
  wrongBytes,
);
elements.get("audio-file").files = [slowWrong];
elements.get("audio-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "verifying",
);

const secondSource = new BytesFile(
  "unbound.json",
  new TextEncoder().encode(JSON.stringify({
    schemaVersion: 1,
    segments: [{startMs: 0, endMs: 1_000, text: "second"}],
  })),
);
confirmAnswer = true;
elements.get("segments-file").files = [secondSource];
elements.get("segments-file").dispatch("change");
await settleUntil(
  () => elements.get("audio-state").dataset.state === "loaded",
);
slowWrong.release();
await settleUntil(
  () => elements.get("audio-state").dataset.state === "loaded",
);
assert.doesNotMatch(
  elements.get("audio-state").textContent,
  /绑定一致|期望 SHA|实际 SHA/u,
);

console.log("AUDIO-BINDING-DOM: PASS");
