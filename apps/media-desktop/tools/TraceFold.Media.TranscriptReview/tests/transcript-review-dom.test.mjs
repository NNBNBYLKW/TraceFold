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
    this._currentTime = 0;
    this.currentTimeWrites = 0;
    this.duration = 10;
    this.src = "";
    this.playCalls = 0;
    this.pauseCalls = 0;
    this.focusCalls = 0;
    this.scrollIntoViewCalls = 0;
    this.clickCalls = 0;
    this.replaceChildrenCalls = 0;
  }
  addEventListener(name, listener, options = {}) {
    const listeners = this.listeners.get(name) ?? [];
    listeners.push({listener, once: options.once === true});
    this.listeners.set(name, listeners);
  }
  removeEventListener(name, listener) {
    const listeners = this.listeners.get(name) ?? [];
    this.listeners.set(name, listeners.filter((entry) => entry.listener !== listener));
  }
  dispatch(name) {
    const listeners = [...(this.listeners.get(name) ?? [])];
    for (const entry of listeners) {
      entry.listener();
      if (entry.once) this.removeEventListener(name, entry.listener);
    }
  }
  append(...values) { this.children.push(...values); }
  replaceChildren(...values) {
    this.replaceChildrenCalls += 1;
    this.children = [...values];
  }
  setAttribute(name, value) { this.attributes.set(name, String(value)); }
  removeAttribute(name) { this.attributes.delete(name); }
  get currentTime() { return this._currentTime; }
  set currentTime(value) {
    this.currentTimeWrites += 1;
    this._currentTime = value;
  }
  load() {}
  click() { this.clickCalls += 1; }
  play() { this.playCalls += 1; }
  pause() { this.pauseCalls += 1; }
  focus(options) {
    this.focusCalls += 1;
    this.focusOptions ??= [];
    this.focusOptions.push(options);
  }
  scrollIntoView() { this.scrollIntoViewCalls += 1; }
  querySelector(selector) {
    const match = selector.match(/^textarea\[data-segment-index="(\d+)"\]$/);
    if (!match) throw new Error(`Unsupported selector: ${selector}`);
    const walk = (node) => {
      if (node.children.length === 0 && node.dataset?.segmentIndex === match[1]) return node;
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
  "resume-file", "resume-pick", "resume-file-status",
  "player", "audio-state", "current-segment", "locate-current",
  "locate-current-state", "format",
  "download-corrected", "download-export", "review-id",
  "keyword-query", "keyword-state", "keyword-previous", "keyword-next",
];
const elements = new Map(ids.map((id) => [id, new FakeElement(id)]));
const windowListeners = new Map();
const document = {
  getElementById: (id) => elements.get(id),
  createElement: (tag) => new FakeElement(tag),
};
const frames = [];
let prepareCall = 0;
let explicitLocateFocusCalls = 0;
const firstTemplate = {
  sourceSha256: "a".repeat(64),
  corrections: [
    {segmentIndex: 0, expectedStartMs: 0, expectedEndMs: 1000, expectedText: "first", correctedText: "first"},
    {segmentIndex: 1, expectedStartMs: 1000, expectedEndMs: 2000, expectedText: "", correctedText: ""},
    {segmentIndex: 2, expectedStartMs: 3000, expectedEndMs: 5000, expectedText: "long", correctedText: "long"},
    {segmentIndex: 3, expectedStartMs: 4000, expectedEndMs: 6000, expectedText: "latest", correctedText: "无可显示文字"},
  ],
};
const firstProvenance = {
  sourceKind: "whisper.cpp-json",
  rawSourceSha256: "c".repeat(64),
  normalizedSegmentJsonSha256: "a".repeat(64),
  translationStatus: "source-language",
};
const secondTemplate = {
  sourceSha256: "b".repeat(64),
  corrections: [
    {segmentIndex: 0, expectedStartMs: 0, expectedEndMs: 7000, expectedText: "replacement", correctedText: "replacement"},
  ],
};
const resumedTemplate = {
  sourceSha256: "b".repeat(64),
  corrections: [
    {
      segmentIndex: 0,
      expectedStartMs: 0,
      expectedEndMs: 7000,
      expectedText: "replacement",
      correctedText: "resumed replacement",
    },
  ],
};
const secondProvenance = {
  sourceKind: "segments-v1",
  rawSourceSha256: "b".repeat(64),
  normalizedSegmentJsonSha256: null,
  translationStatus: null,
};
const response = (value, status = 200) => ({
  ok: status >= 200 && status < 300,
  status,
  json: async () => value,
});
let confirmAnswer = true;
let confirmCalls = 0;
let holdResume = false;
let releaseResume;
let failNextResume = false;
let holdExport = false;
let releaseExport;
const fetch = async (url, options = {}) => {
  if (url === "/api/health") return response({reviewId: "review-test"});
  if (url === "/api/prepare") {
    prepareCall += 1;
    const currentTemplate = prepareCall === 1 ? firstTemplate : secondTemplate;
    const provenance = prepareCall === 1 ? firstProvenance : secondProvenance;
    return response({
      status: "ok",
      ...provenance,
      sourceSha256: currentTemplate.sourceSha256,
      template: structuredClone(currentTemplate),
    });
  }
  if (url === "/api/resume") {
    if (failNextResume) {
      return response({
        code: "resume_source_mismatch",
        message: "source mismatch",
      }, 400);
    }
    const value = {
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: "b".repeat(64),
      normalizedSegmentJsonSha256: null,
      translationStatus: null,
      sourceSha256: resumedTemplate.sourceSha256,
      correctionsApplied: 1,
      template: structuredClone(resumedTemplate),
    };
    if (holdResume) {
      return await new Promise((resolve) => {
        releaseResume = () => resolve(response(value));
      });
    }
    return response(value);
  }
  if (url === "/api/export") {
    const value = {
      status: "ok",
      sourceKind: "segments-v1",
      rawSourceSha256: "b".repeat(64),
      normalizedSegmentJsonSha256: null,
      translationStatus: null,
      sourceSha256: "b".repeat(64),
      correctedSha256: "d".repeat(64),
      correctionsApplied: 1,
      correctedJson: "{\"schemaVersion\":1,\"segments\":[]}\n",
      exportedText: "1\n00:00:00,000 --> 00:00:01,000\nsnapshot\n",
    };
    if (holdExport) {
      return await new Promise((resolve) => {
        releaseExport = () => resolve(response(value));
      });
    }
    return response(value);
  }
  throw new Error(`Unexpected fetch: ${url} ${options.method ?? "GET"}`);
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
    createObjectURL: () => "blob:review",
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
    confirm: () => {
      confirmCalls += 1;
      return confirmAnswer;
    },
  },
});
const module = new vm.SourceTextModule(source, {context, identifier: sourcePath});
await module.link(() => { throw new Error("Unexpected module dependency"); });
await module.evaluate();
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.equal(elements.get("resume-file-status").textContent, "尚未载入校正稿");
assert.equal(elements.get("resume-pick").disabled, true);
assert.equal(elements.get("resume-file").disabled, true);
const segmentsClickCallsBeforeButton = elements.get("segments-file").clickCalls;
elements.get("segments-pick").dispatch("click");
assert.equal(
  elements.get("segments-file").clickCalls,
  segmentsClickCallsBeforeButton + 1,
);

function flushFrames() {
  while (frames.length > 0) frames.shift()();
}

async function settleUntil(predicate) {
  for (let attempt = 0; attempt < 20; attempt += 1) {
    await Promise.resolve();
    await new Promise((resolve) => setImmediate(resolve));
    if (predicate()) return;
  }
  throw new Error("DOM state did not settle.");
}

const segmentsFile = {
  name: "segments-initial.json",
  arrayBuffer: async () => new TextEncoder().encode(
    JSON.stringify({segments: []}),
  ).buffer,
};
elements.get("segments-file").files = [segmentsFile];
elements.get("segments-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.equal(elements.get("resume-pick").disabled, false);
assert.equal(elements.get("resume-file").disabled, false);
const resumeClickCallsBeforeButton = elements.get("resume-file").clickCalls;
elements.get("resume-pick").dispatch("click");
assert.equal(
  elements.get("resume-file").clickCalls,
  resumeClickCallsBeforeButton + 1,
);
flushFrames();
assert.equal(elements.get("segments").children.length, 4);
assert.match(
  elements.get("review-state").textContent,
  /whisper\.cpp 原文语言.*原始 JSON SHA cccccccccccc.*规范分段 SHA aaaaaaaaaaaa/,
);
assert.doesNotMatch(
  elements.get("review-state").textContent,
  /model|systeminfo|token/,
);
const segmentRendersAfterLoad = elements.get("segments").replaceChildrenCalls;
assert.equal(elements.get("locate-current").disabled, true);
assert.match(
  elements.get("locate-current-state").textContent,
  /先选择合成音频并等待元数据/,
);

const audio = elements.get("player");
audio.readyState = 0;
elements.get("audio-file").files = [{name: "first.wav"}];
elements.get("audio-file").dispatch("change");
assert.equal(elements.get("locate-current").disabled, true);
assert.match(
  elements.get("locate-current-state").textContent,
  /等待音频元数据/,
);
audio.readyState = 1;
audio.dispatch("loadedmetadata");
flushFrames();

audio.currentTime = 0.5;
audio.dispatch("timeupdate");
flushFrames();
assert.match(elements.get("current-segment").textContent, /第 1 段.*first/);

audio.currentTime = 1.2;
audio.dispatch("timeupdate");
flushFrames();
assert.equal(elements.get("current-segment").dataset.state, "empty-text");
assert.match(elements.get("current-segment").textContent, /无可显示文字/);

audio.currentTime = 2.5;
audio.dispatch("seeked");
flushFrames();
assert.equal(elements.get("current-segment").dataset.state, "gap");

audio.currentTime = 4.5;
audio.dispatch("timeupdate");
flushFrames();
assert.equal(elements.get("current-segment").dataset.state, "active");
assert.match(elements.get("current-segment").textContent, /第 4 段.*无可显示文字/);
assert.equal(audio.playCalls, 0);
assert.equal(audio.pauseCalls, 0);
assert.equal(elements.get("player").focusCalls, 0);
assert.equal(elements.get("segments").replaceChildrenCalls, segmentRendersAfterLoad);
assert.equal(
  elements.get("segments").children[0].children[1].value,
  "first",
);
const locateButton = elements.get("locate-current");
assert.equal(locateButton.disabled, false);
const locateWritesBefore = audio.currentTimeWrites;
const locatePlayCallsBefore = audio.playCalls;
const locatePauseCallsBefore = audio.pauseCalls;
const locateDownloadStateBefore = [
  elements.get("download-corrected").disabled,
  elements.get("download-export").disabled,
];
const fourthCard = elements.get("segments").children[3];
const fourthTextarea = fourthCard.children[1];
fourthCard.children[0].children[1].onclick();
assert.equal(fourthCard.children[2].hidden, false);
const fourthValueBefore = fourthTextarea.value;
const fourthFocusBefore = fourthTextarea.focusCalls;
const fourthCardScrollBefore = fourthCard.scrollIntoViewCalls;
const fourthScrollBefore = fourthTextarea.scrollIntoViewCalls;
locateButton.dispatch("click");
assert.equal(fourthCard.scrollIntoViewCalls, fourthCardScrollBefore);
assert.equal(fourthTextarea.scrollIntoViewCalls, fourthScrollBefore + 1);
assert.equal(fourthTextarea.focusCalls, fourthFocusBefore + 1);
explicitLocateFocusCalls += 1;
assert.equal(fourthTextarea.focusOptions.at(-1).preventScroll, true);
assert.equal(fourthTextarea.value, fourthValueBefore);
assert.equal(audio.currentTimeWrites, locateWritesBefore);
assert.equal(audio.playCalls, locatePlayCallsBefore);
assert.equal(audio.pauseCalls, locatePauseCallsBefore);
assert.deepEqual(
  [
    elements.get("download-corrected").disabled,
    elements.get("download-export").disabled,
  ],
  locateDownloadStateBefore,
);
assert.match(
  elements.get("locate-current-state").textContent,
  /播放头 00:00:04\.500 所在第 4 段.*可直接编辑/,
);

audio.currentTime = 2.5;
audio.dispatch("seeked");
const fourthScrollAfterLocate = fourthCard.scrollIntoViewCalls;
const fourthTextareaScrollAfterLocate =
  fourthTextarea.scrollIntoViewCalls;
const fourthFocusAfterLocate = fourthTextarea.focusCalls;
locateButton.dispatch("click");
assert.equal(elements.get("locate-current-state").dataset.state, "gap");
assert.match(
  elements.get("locate-current-state").textContent,
  /字幕段之间的空隙.*未移动校对位置/,
);
assert.equal(fourthCard.scrollIntoViewCalls, fourthScrollAfterLocate);
assert.equal(
  fourthTextarea.scrollIntoViewCalls,
  fourthTextareaScrollAfterLocate,
);
assert.equal(fourthTextarea.focusCalls, fourthFocusAfterLocate);

audio.currentTime = 1.2;
audio.dispatch("timeupdate");
const emptyCard = elements.get("segments").children[1];
const emptyTextarea = emptyCard.children[1];
locateButton.dispatch("click");
assert.equal(emptyCard.scrollIntoViewCalls, 0);
assert.equal(emptyTextarea.scrollIntoViewCalls, 1);
assert.equal(emptyTextarea.focusCalls, 1);
explicitLocateFocusCalls += 1;
audio.currentTime = 4.5;

elements.get("keyword-query").value = "无可显示文字";
const fourthCardScrollBeforeKeyword =
  elements.get("segments").children[3].scrollIntoViewCalls;
elements.get("keyword-next").dispatch("click");
assert.equal(audio.currentTime, 4);
assert.match(elements.get("keyword-state").textContent, /匹配 1\/1：第 4 段/);
assert.equal(
  elements.get("segments").children[3].dataset.keywordMatch,
  "current",
);
assert.equal(
  elements.get("segments").children[3].scrollIntoViewCalls,
  fourthCardScrollBeforeKeyword + 1,
);
assert.equal(audio.playCalls, 0);
assert.equal(audio.pauseCalls, 0);

elements.get("keyword-query").dispatch("input");
assert.match(elements.get("keyword-state").textContent, /请重新查找/);
assert.equal(
  elements.get("segments").children[3].dataset.keywordMatch,
  undefined,
);

elements.get("keyword-query").value = "first";
elements.get("keyword-next").dispatch("click");
assert.equal(audio.currentTime, 0);
const editedTextarea = elements.get("segments").children[0].children[1];
assert.equal(windowListeners.has("beforeunload"), false);
editedTextarea.value = "changed text";
editedTextarea.oninput();
assert.equal(windowListeners.has("beforeunload"), true);
const dirtyBeforeUnload = {
  defaultPrevented: false,
  preventDefault() {
    this.defaultPrevented = true;
  },
  returnValue: undefined,
};
windowListeners.get("beforeunload")(dirtyBeforeUnload);
assert.equal(dirtyBeforeUnload.defaultPrevented, true);
assert.equal(dirtyBeforeUnload.returnValue, "");
assert.equal(editedTextarea.value, "changed text");
windowListeners.get("pagehide")({persisted: true});
assert.equal(editedTextarea.value, "changed text");
assert.match(elements.get("keyword-state").textContent, /旧关键词命中已清除/);
assert.equal(
  elements.get("segments").children[0].dataset.keywordMatch,
  undefined,
);
editedTextarea.value = "first";
editedTextarea.oninput();
assert.equal(windowListeners.has("beforeunload"), false);

audio.readyState = 0;
elements.get("keyword-query").value = "first";
elements.get("keyword-next").dispatch("click");
assert.match(elements.get("keyword-state").textContent, /音频元数据加载后定位/);
const writesBeforeStaleKeywordMetadata = audio.currentTimeWrites;
editedTextarea.value = "changed text";
editedTextarea.oninput();
audio.readyState = 1;
audio.dispatch("loadedmetadata");
flushFrames();
assert.equal(audio.currentTimeWrites, writesBeforeStaleKeywordMetadata);
assert.equal(audio.playCalls, 0);
assert.equal(audio.pauseCalls, 0);
const manualSeek = elements.get("segments").children[0].children[0].children[0];
manualSeek.onclick();
assert.equal(audio.currentTimeWrites, writesBeforeStaleKeywordMetadata + 1);
editedTextarea.value = "first";
editedTextarea.oninput();

// Replacing the audio clears the old indicator before a new metadata event.
audio.currentTime = 4.5;
elements.get("audio-file").files = [{name: "second.wav"}];
elements.get("audio-file").dispatch("change");
assert.match(elements.get("current-segment").textContent, /second\.wav/);
audio.currentTime = 0.5;
audio.dispatch("timeupdate");
flushFrames();
assert.match(elements.get("current-segment").textContent, /第 1 段.*first/);

// Replacing the segment source rebuilds indices once and cannot retain the
// prior segment text after the next playback event.
const oldSourceTextareaFocusBeforeSwitch = editedTextarea.focusCalls;
audio.readyState = 1;
elements.get("segments-file").files = [{
  name: "segments-second.json",
  arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
}];
elements.get("segments-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
flushFrames();
audio.currentTime = 0.5;
audio.dispatch("timeupdate");
flushFrames();
assert.match(elements.get("current-segment").textContent, /第 1 段.*replacement/);
assert.doesNotMatch(elements.get("current-segment").textContent, /latest|first/);
assert.match(elements.get("review-state").textContent, /分段 JSON · SHA bbbbbbbbbbbb/);
assert.doesNotMatch(elements.get("review-state").textContent, /whisper\.cpp/);
audio.currentTime = 0.5;
audio.dispatch("timeupdate");
const replacementCard = elements.get("segments").children[0];
const replacementTextareaForLocate = replacementCard.children[1];
locateButton.dispatch("click");
assert.equal(replacementCard.scrollIntoViewCalls, 0);
assert.equal(replacementTextareaForLocate.scrollIntoViewCalls, 1);
assert.equal(replacementTextareaForLocate.focusCalls, 1);
explicitLocateFocusCalls += 1;
assert.equal(
  editedTextarea.focusCalls,
  oldSourceTextareaFocusBeforeSwitch,
);
assert.match(
  elements.get("locate-current-state").textContent,
  /第 1 段.*可直接编辑/,
);

const replacementTextarea = elements.get("segments").children[0].children[1];
replacementTextarea.value = "unsaved replacement";
replacementTextarea.oninput();
confirmAnswer = false;
const confirmCallsBeforeCancel = confirmCalls;
elements.get("resume-file").files = [
  {
    name: "resume-cancelled.corrected.json",
    arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
  },
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
assert.equal(confirmCalls, confirmCallsBeforeCancel + 1);
assert.equal(replacementTextarea.value, "unsaved replacement");
assert.match(elements.get("status").textContent, /当前草稿保持不变/);
assert.equal(elements.get("resume-file").value, "");
assert.equal(elements.get("resume-file-status").textContent, "尚未载入校正稿");

// Reset to a clean draft through a normal source reload.
elements.get("segments-file").files = [{
  name: "segments-resume-base.json",
  arrayBuffer: async () => new TextEncoder().encode(
    JSON.stringify({fixture: "resume-base"}),
  ).buffer,
}];
confirmAnswer = true;
elements.get("segments-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));

confirmAnswer = true;
const successfulResumeFile = {
  name: "resume-success.corrected.json",
  arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
};
elements.get("resume-file").files = [
  successfulResumeFile,
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.equal(
  elements.get("segments").children[0].children[1].value,
  "resumed replacement",
);
assert.equal(
  elements.get("resume-file-status").textContent,
  "resume-success.corrected.json",
);
assert.equal(elements.get("resume-file").value, "");

// A picker cancellation and a failed replacement preserve the last successful
// display name. The visible button always reopens the now-cleared native input.
elements.get("resume-file").files = [];
elements.get("resume-file").dispatch("change");
assert.equal(
  elements.get("resume-file-status").textContent,
  "resume-success.corrected.json",
);
const resumeClickCallsBeforeRepeat = elements.get("resume-file").clickCalls;
elements.get("resume-pick").dispatch("click");
assert.equal(
  elements.get("resume-file").clickCalls,
  resumeClickCallsBeforeRepeat + 1,
);
elements.get("resume-file").files = [successfulResumeFile];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.equal(
  elements.get("resume-file-status").textContent,
  "resume-success.corrected.json",
);

failNextResume = true;
elements.get("resume-file").files = [
  {
    name: "resume-failed.corrected.json",
    arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
  },
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.match(elements.get("status").textContent, /载入校正稿失败/);
assert.equal(
  elements.get("resume-file-status").textContent,
  "resume-success.corrected.json",
);
failNextResume = false;

const dirtyAfterSuccessTextarea =
  elements.get("segments").children[0].children[1];
dirtyAfterSuccessTextarea.value = "dirty after successful resume";
dirtyAfterSuccessTextarea.oninput();
confirmAnswer = false;
const confirmsBeforeDirtyAfterSuccess = confirmCalls;
elements.get("resume-file").files = [
  {
    name: "resume-dirty-cancel.corrected.json",
    arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
  },
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
assert.equal(confirmCalls, confirmsBeforeDirtyAfterSuccess + 1);
assert.equal(
  dirtyAfterSuccessTextarea.value,
  "dirty after successful resume",
);
assert.equal(
  elements.get("resume-file-status").textContent,
  "resume-success.corrected.json",
);
confirmAnswer = true;
dirtyAfterSuccessTextarea.value = "resumed replacement";
dirtyAfterSuccessTextarea.oninput();

const lateResumeTextarea =
  elements.get("segments").children[0].children[1];
lateResumeTextarea.value = "edit before resume";
lateResumeTextarea.oninput();
holdResume = true;
elements.get("resume-file").files = [
  {
    name: "resume-late.corrected.json",
    arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
  },
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
assert.equal(
  elements.get("resume-file-status").textContent,
  "resume-success.corrected.json",
);
lateResumeTextarea.value = "edit while resume waits";
lateResumeTextarea.oninput();
releaseResume();
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.equal(lateResumeTextarea.value, "edit while resume waits");
assert.match(elements.get("status").textContent, /旧校正稿未覆盖当前内容/);
assert.equal(
  elements.get("resume-file-status").textContent,
  "resume-success.corrected.json",
);

holdResume = true;
elements.get("resume-file").files = [
  {
    name: "resume-source-stale.corrected.json",
    arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
  },
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
elements.get("segments-file").files = [{
  name: "segments-source-switch.json",
  arrayBuffer: async () => new TextEncoder().encode(
    JSON.stringify({fixture: "source-switch"}),
  ).buffer,
}];
elements.get("segments-file").dispatch("change");
await settleUntil(() =>
  elements.get("segments").children[0]?.children[1]?.value === "replacement");
assert.equal(elements.get("resume-file-status").textContent, "尚未载入校正稿");
releaseResume();
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.equal(
  elements.get("segments").children[0].children[1].value,
  "replacement",
);
assert.equal(elements.get("resume-file-status").textContent, "尚未载入校正稿");

const exportRaceTextarea = elements.get("segments").children[0].children[1];
exportRaceTextarea.value = "snapshot A";
exportRaceTextarea.oninput();
holdExport = true;
elements.get("download-corrected").dispatch("click");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
assert.equal(
  typeof releaseExport,
  "function",
  elements.get("status").textContent,
);
exportRaceTextarea.value = "newer draft B";
exportRaceTextarea.oninput();
releaseExport();
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.match(elements.get("status").textContent, /不匹配当前草稿/);
confirmAnswer = false;
const confirmsBeforeDelayedExportResume = confirmCalls;
elements.get("resume-file").files = [
  {
    name: "resume-delayed-export-cancelled.corrected.json",
    arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
  },
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
assert.equal(
  confirmCalls,
  confirmsBeforeDelayedExportResume + 1,
);
assert.equal(exportRaceTextarea.value, "newer draft B");

elements.get("segments-file").files = [{
  name: "segments-export.json",
  arrayBuffer: async () => new TextEncoder().encode(
    JSON.stringify({fixture: "export"}),
  ).buffer,
}];
confirmAnswer = true;
elements.get("segments-file").dispatch("change");
await settleUntil(() =>
  elements.get("segments").children[0]?.children[1]?.value === "replacement");
const subtitleOnlyTextarea = elements.get("segments").children[0].children[1];
subtitleOnlyTextarea.value = "subtitle-only dirty draft";
subtitleOnlyTextarea.oninput();
holdExport = true;
elements.get("download-export").dispatch("click");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
releaseExport();
for (let index = 0; index < 8; index += 1) await Promise.resolve();
await new Promise((resolve) => setImmediate(resolve));
assert.match(elements.get("status").textContent, /不解除续校覆盖保护/);
confirmAnswer = false;
const confirmsBeforeSubtitleResume = confirmCalls;
elements.get("resume-file").files = [
  {
    name: "resume-subtitle-cancelled.corrected.json",
    arrayBuffer: async () => new TextEncoder().encode("{}").buffer,
  },
];
elements.get("resume-file").dispatch("change");
for (let index = 0; index < 8; index += 1) await Promise.resolve();
assert.equal(confirmCalls, confirmsBeforeSubtitleResume + 1);
assert.equal(
  subtitleOnlyTextarea.value,
  "subtitle-only dirty draft",
);
const subtitleDirtyBeforeUnload = {
  defaultPrevented: false,
  preventDefault() {
    this.defaultPrevented = true;
  },
  returnValue: undefined,
};
windowListeners.get("beforeunload")(subtitleDirtyBeforeUnload);
assert.equal(subtitleDirtyBeforeUnload.defaultPrevented, true);

subtitleOnlyTextarea.value = "replacement";
subtitleOnlyTextarea.oninput();
assert.equal(windowListeners.has("beforeunload"), false);

subtitleOnlyTextarea.value = "corrected export draft";
subtitleOnlyTextarea.oninput();
holdExport = false;
elements.get("download-corrected").dispatch("click");
await settleUntil(
  () => elements.get("status").textContent.includes("已发起下载校正 JSON"),
  "corrected export guard reset",
);
assert.equal(windowListeners.has("beforeunload"), false);
assert.match(elements.get("status").textContent, /磁盘落盘未经本页核验/);

subtitleOnlyTextarea.value = "subtitle remains dirty";
subtitleOnlyTextarea.oninput();
elements.get("download-export").dispatch("click");
await settleUntil(
  () => elements.get("status").textContent.includes("字幕导出不解除"),
  "formatted export keeps guard",
);
const formattedExportBeforeUnload = {
  defaultPrevented: false,
  preventDefault() {
    this.defaultPrevented = true;
  },
  returnValue: undefined,
};
windowListeners.get("beforeunload")(formattedExportBeforeUnload);
assert.equal(formattedExportBeforeUnload.defaultPrevented, true);

subtitleOnlyTextarea.value = "replacement";
subtitleOnlyTextarea.oninput();
assert.equal(windowListeners.has("beforeunload"), false);

console.log(JSON.stringify({
  status: "Passed",
  gapIndicator: true,
  emptyTextIndicator: true,
  overlapLatestStart: true,
  audioSwitchClearsIndicator: true,
  segmentSwitchRebuildsIndex: true,
  locateCurrentExplicitOnly: true,
  locateCurrentUsesActualPlaybackTime: true,
  locateCurrentFocusesEditableSegment: true,
  locateCurrentGapDoesNotFocusSegment: true,
  locateCurrentNoSeekPlayPauseOrDraftMutation: true,
  staleSourceLocateCannotFocusOldCard: true,
  playbackCommands: 0,
  automaticFocusChanges: 0,
  explicitLocateFocusChanges: explicitLocateFocusCalls,
  draftMutation: 0,
  domRebuildsDuringPlayback: 0,
  keywordNavigationSeeksWithoutPlayback: true,
  keywordEditClearsOldMatches: true,
  staleKeywordSeekAfterEdit: 0,
  laterManualSeekWrites: 1,
  whisperProvenanceVisible: true,
  whisperPrivateFieldsHidden: true,
  sourceKindSwitchClearsWhisperProvenance: true,
  resumeCancelPreservesDraft: true,
  lateResumeDoesNotOverwriteNewEdit: true,
  resumeSuccessfulFileNameVisible: true,
  resumeFailureKeepsPreviousFileName: true,
  resumePickerReusable: true,
  resumeDirtyCancelKeepsPreviousFileName: true,
  sourceSwitchDiscardsPendingResume: true,
  delayedCorrectedExportKeepsNewDirty: true,
  subtitleExportKeepsDirty: true,
  beforeUnloadProtectsDraftWithoutSnapshot: true,
  beforeUnloadDoesNotMutationallyCleanUp: true,
  revertedEquivalentDraftClearsGuard: true,
  correctedJsonInitiatedDownloadMarksRecoverableSnapshot: true,
  formattedExportDoesNotClearGuard: true,
}));
