import {
  buildPlaybackSegmentIndex,
  bytesToBase64,
  cancelDeferredAudioSeek,
  captureExportSnapshot,
  createGenerationGate,
  findKeywordMatches,
  hashFileSha256,
  locatePlaybackSegment,
  playbackSegmentIsEmpty,
  playbackSegmentText,
  safeDownloadStem,
  selectKeywordMatch,
  seekAudioToSegment,
} from "/review-core.js";

const $ = (id) => document.getElementById(id);
const sourceGeneration = createGenerationGate();
const sourceCandidateGeneration = createGenerationGate();
const audioGeneration = createGenerationGate();
const audioBindingGeneration = createGenerationGate();
const resumeGeneration = createGenerationGate();
let sourceFile;
let sourceBase64;
let template;
let sourceProvenance;
let templateGeneration = 0;
let audioFile;
let audioUrl;
let sourceAudioBinding;
let audioBindingState = "unbound";
let audioBindingMessage = "";
let verifiedAudioIdentity;
let audioMetadataDescription = "尚未选择音频。";
let playbackIndex;
let currentPlaybackKey;
let playbackFrame;
let segmentCards = new Map();
let keywordMatches = [];
let keywordCurrentSegmentIndex;
let keywordQuery = "";
let keywordIntentGeneration = 0;
let draftDirty = false;
let draftRevision = 0;
let recoverableSegmentTexts = new Map();
let originalSegmentTexts = new Map();
const baselineDiffSegmentIndexes = new Set();
const originalDiffSegmentIndexes = new Set();
let beforeUnloadGuardAttached = false;
let sourceCandidateName;
let segmentPreview;
let segmentPreviewGeneration = 0;
let expectedPreviewSeek;
let previewButtons = new Map();
let seekButtons = new Map();
const audioIdentityCache = new WeakMap();

const resumeFileIdleText = "尚未载入校正稿";

function setStatus(text, state = "info") {
  $("status").textContent = text;
  $("status").dataset.state = state;
}

function setPreviewState(text, state = "idle") {
  $("segment-preview-state").textContent = text;
  $("segment-preview-state").dataset.state = state;
}

function setResumeFileStatus(fileName) {
  const status = $("resume-file-status");
  if (typeof fileName === "string" && fileName.length > 0) {
    status.textContent = fileName;
    status.dataset.state = "loaded";
    return;
  }
  status.textContent = resumeFileIdleText;
  status.dataset.state = "idle";
}

function setLocateCurrentState(text, state = "idle") {
  $("locate-current-state").textContent = text;
  $("locate-current-state").dataset.state = state;
}

function shortSha256(value) {
  return typeof value === "string" && value.length >= 12
    ? `${value.slice(0, 12)}…`
    : "不可用";
}

function audioBindingNavigationAllowed() {
  return !sourceAudioBinding || audioBindingState === "verified";
}

function audioBindingNavigationBlocker() {
  if (audioBindingNavigationAllowed()) return null;
  if (!audioFile) {
    return "合并稿声明了参考音频身份；请选择与声明长度和 SHA-256 一致的本地音频后再试听或跳转。";
  }
  if (audioBindingState === "verifying") {
    return "正在核对所选本地音频的长度与 SHA-256；完成前不执行试听或跳转。";
  }
  if (audioBindingState === "mismatch") {
    return `所选音频与合并稿声明不一致；${audioBindingMessage} 试听和片段跳转已停用。`;
  }
  if (audioBindingState === "unavailable") {
    return `无法核验所选音频；${audioBindingMessage} 试听和片段跳转已停用。`;
  }
  return "参考音频身份尚未通过核验；试听和片段跳转已停用。";
}

function renderAudioStatus() {
  const state = $("audio-state");
  if (!sourceAudioBinding) {
    state.textContent = audioFile
      ? audioMetadataDescription
      : "尚未选择音频。";
    state.dataset.state = audioFile ? "loaded" : "idle";
    return;
  }
  if (!audioFile) {
    state.textContent =
      "合并稿声明了参考音频身份；请选择对应本地音频。" +
      "文件只在浏览器内按分片计算长度和 SHA-256，不会上传。";
    state.dataset.state = "waiting";
    return;
  }
  if (audioBindingState === "verifying") {
    state.textContent =
      `正在核对 ${audioFile.name} 的字节长度与 SHA-256；` +
      "完成前试听、片段跳转和当前段定位均停用。";
    state.dataset.state = "verifying";
    return;
  }
  if (audioBindingState === "verified") {
    state.textContent =
      `音频已与合并稿绑定一致：${verifiedAudioIdentity.lengthBytes} 字节，` +
      `SHA ${shortSha256(verifiedAudioIdentity.sha256)}。` +
      audioMetadataDescription;
    state.dataset.state = "verified";
    return;
  }
  state.textContent = `${audioFile.name}：${audioBindingMessage}`;
  state.dataset.state = audioBindingState;
}

function syncAudioBindingControls() {
  const blocked = Boolean(
    sourceAudioBinding && audioBindingState !== "verified",
  );
  $("player").controls = !blocked;
  for (const button of seekButtons.values()) {
    button.disabled = blocked;
  }
  for (const button of previewButtons.values()) {
    button.disabled = blocked;
  }
}

function setAudioBindingState(state, message = "") {
  audioBindingState = state;
  audioBindingMessage = message;
  if (
    sourceAudioBinding
    && state !== "verified"
    && audioFile
  ) {
    stopSegmentPreview({
      message:
        state === "verifying"
          ? "正在核对参考音频；旧试听已停止。"
          : message,
      state: state === "verifying" ? "info" : "failed",
      pause: true,
    });
    try {
      $("player").pause();
    } catch {
      // The binding gate remains authoritative even if native pause fails.
    }
  }
  renderAudioStatus();
  syncAudioBindingControls();
  syncButtons();
  schedulePlaybackIndicator();
}

function resetAudioBindingForSource(binding) {
  sourceAudioBinding = binding ?? null;
  verifiedAudioIdentity = undefined;
  audioBindingGeneration.begin();
  if (sourceAudioBinding) {
    setAudioBindingState(
      audioFile ? "waiting" : "waiting",
      "参考音频身份尚未核验。",
    );
  } else {
    setAudioBindingState("unbound");
  }
}

function resetResumeFileStatus() {
  $("resume-file").value = "";
  setResumeFileStatus();
}

function setSourceSelectionState(candidateState = "") {
  const current = sourceFile
    ? `当前：${sourceFile.name}`
    : "当前：尚未载入";
  const candidate = sourceCandidateName
    ? `候选：${sourceCandidateName}${
      candidateState.length > 0 ? `（${candidateState}）` : ""
    }`
    : "候选：无";
  const state = $("segments-selection-state");
  state.textContent = `${current}；${candidate}。`;
  state.dataset.state = sourceCandidateName
    ? candidateState.includes("无法")
      ? "failed"
      : "candidate"
    : sourceFile
      ? "loaded"
      : "idle";
}

function captureActiveSourceBinding() {
  return {
    sourceGeneration: sourceGeneration.current(),
    resumeGeneration: resumeGeneration.current(),
    templateGeneration,
    draftRevision,
    sourceFile,
  };
}

function activeSourceBindingIsCurrent(binding) {
  return sourceGeneration.isCurrent(binding.sourceGeneration)
    && resumeGeneration.isCurrent(binding.resumeGeneration)
    && templateGeneration === binding.templateGeneration
    && draftRevision === binding.draftRevision
    && sourceFile === binding.sourceFile;
}

function replaceRecoverableSegmentSnapshot(corrections) {
  recoverableSegmentTexts = new Map();
  originalSegmentTexts = new Map();
  baselineDiffSegmentIndexes.clear();
  originalDiffSegmentIndexes.clear();
  for (const segment of corrections ?? []) {
    if (Number.isInteger(segment?.segmentIndex)) {
      const correctedText = String(segment.correctedText ?? "");
      const expectedText = String(segment.expectedText ?? "");
      recoverableSegmentTexts.set(
        segment.segmentIndex,
        correctedText,
      );
      originalSegmentTexts.set(
        segment.segmentIndex,
        expectedText,
      );
      if (correctedText !== expectedText) {
        originalDiffSegmentIndexes.add(segment.segmentIndex);
      }
    }
  }
  draftDirty = false;
  syncBeforeUnloadGuard();
}

function updateSegmentDraftProtection(segmentIndex, correctedText) {
  const baseline = recoverableSegmentTexts.get(segmentIndex) ?? "";
  const original = originalSegmentTexts.get(segmentIndex) ?? "";
  if (correctedText === baseline) {
    baselineDiffSegmentIndexes.delete(segmentIndex);
  } else {
    baselineDiffSegmentIndexes.add(segmentIndex);
  }
  if (correctedText === original) {
    originalDiffSegmentIndexes.delete(segmentIndex);
  } else {
    originalDiffSegmentIndexes.add(segmentIndex);
  }
  draftDirty =
    baselineDiffSegmentIndexes.size > 0
    && originalDiffSegmentIndexes.size > 0;
  syncBeforeUnloadGuard();
}

function rejectCandidateAfterSessionChange(fileName) {
  sourceCandidateName = fileName;
  setSourceSelectionState("当前会话已变化，未替换");
  setStatus(
    `候选 ${fileName} 核验期间当前会话发生了编辑、续校或导出变化；候选未替换，当前稿仍可继续导出，可重新选择该文件。`,
    "info",
  );
}

function formatMs(value) {
  const hours = Math.floor(value / 3_600_000);
  const minutes = Math.floor(value / 60_000) % 60;
  const seconds = Math.floor(value / 1_000) % 60;
  const milliseconds = value % 1_000;
  return `${String(hours).padStart(2, "0")}:${String(minutes).padStart(2, "0")}:${String(seconds).padStart(2, "0")}.${String(milliseconds).padStart(3, "0")}`;
}

function resetPlaybackIndicator(text) {
  currentPlaybackKey = undefined;
  $("current-segment").textContent = text;
  $("current-segment").dataset.state = "idle";
}

function updatePlaybackIndicator(force = false) {
  const player = $("player");
  if (
    sourceAudioBinding
    && audioBindingState !== "verified"
  ) {
    resetPlaybackIndicator(
      audioBindingNavigationBlocker()
      ?? "参考音频身份尚未通过核验。",
    );
    return;
  }
  if (!audioFile || !playbackIndex || player.readyState === 0) {
    if (force) resetPlaybackIndicator(
      audioFile ? "等待音频元数据以识别当前字幕段。" : "尚未选择音频。",
    );
    return;
  }
  const currentTimeMs = Math.max(0, Math.floor(Number(player.currentTime) * 1000));
  const segment = locatePlaybackSegment(playbackIndex, currentTimeMs);
  const key = segment ? `segment:${segment.segmentIndex}` : "gap";
  if (!force && key === currentPlaybackKey) return;
  currentPlaybackKey = key;
  const indicator = $("current-segment");
  if (!segment) {
    indicator.textContent = "当前时间没有字幕段。";
    indicator.dataset.state = "gap";
    return;
  }
  const emptyText = playbackSegmentIsEmpty(segment);
  const text = emptyText ? "无可显示文字" : playbackSegmentText(segment);
  indicator.textContent =
    `当前第 ${segment.segmentIndex + 1} 段 · ` +
    `${formatMs(segment.startMs)}–${formatMs(segment.endMs)} · ${text}`;
  indicator.dataset.state = emptyText ? "empty-text" : "active";
}

function schedulePlaybackIndicator() {
  if (typeof requestAnimationFrame !== "function") {
    updatePlaybackIndicator();
    return;
  }
  if (playbackFrame !== undefined) return;
  playbackFrame = requestAnimationFrame(() => {
    playbackFrame = undefined;
    updatePlaybackIndicator();
  });
}

function previewIsCurrent(preview) {
  return Boolean(preview)
    && segmentPreview === preview
    && segmentPreviewGeneration === preview.generation
    && audioGeneration.isCurrent(preview.audioGeneration)
    && sourceGeneration.isCurrent(preview.sourceGeneration)
    && templateGeneration === preview.templateGeneration
    && audioFile === preview.audioFile
    && segmentCards.get(preview.segmentIndex) === preview.card;
}

function previewMediaMatches(preview) {
  const currentSource = preview.audio.currentSrc || preview.audio.src;
  return currentSource === preview.currentSrc;
}

function syncSegmentPreviewButtons() {
  for (const [segmentIndex, button] of previewButtons) {
    const active =
      segmentPreview?.segmentIndex === segmentIndex
      && segmentPreview?.button === button;
    button.textContent = active ? "停止试听" : "仅试听本段";
    button.dataset.previewState = active ? "active" : "idle";
    button.setAttribute("aria-pressed", String(active));
  }
}

function requestPreviewPause(preview) {
  if (preview.audio.paused === true) return;
  try {
    preview.audio.pause();
  } catch {
    // The preview owner is already invalid; a failed pause cannot make it
    // current again. The next explicit play or audio reset remains separate.
  }
}

function stopSegmentPreview({
  message = "",
  state = "idle",
  pause = true,
} = {}) {
  const preview = segmentPreview;
  if (preview) {
    segmentPreview = undefined;
    segmentPreviewGeneration += 1;
    if (expectedPreviewSeek === preview) expectedPreviewSeek = undefined;
    cancelDeferredAudioSeek(preview.audio);
    if (pause) requestPreviewPause(preview);
    syncSegmentPreviewButtons();
  }
  if (message) setPreviewState(message, state);
}

function completeSegmentPreview(preview, message) {
  if (!previewIsCurrent(preview)) return;
  segmentPreview = undefined;
  segmentPreviewGeneration += 1;
  if (expectedPreviewSeek === preview) expectedPreviewSeek = undefined;
  requestPreviewPause(preview);
  syncSegmentPreviewButtons();
  setPreviewState(message, "completed");
}

function maybeCompleteSegmentPreview() {
  const preview = segmentPreview;
  if (!preview || !previewIsCurrent(preview)) return;
  const player = preview.audio;
  const currentMs = Math.max(
    0,
    Math.floor(Number(player.currentTime) * 1000),
  );
  if (currentMs < preview.endMs || player.ended === true) return;
  completeSegmentPreview(
    preview,
    `第 ${preview.segmentIndex + 1} 段试听完成，已在段尾暂停。`,
  );
}

function previewDurationMs(preview) {
  const duration = Number(preview.audio.duration);
  return Number.isFinite(duration) && duration >= 0
    ? Math.floor(duration * 1000)
    : undefined;
}

function rejectPreviewBeforeStartIfAudioIsTooShort(preview) {
  const durationMs = previewDurationMs(preview);
  if (durationMs === undefined || durationMs > preview.startMs) return false;
  stopSegmentPreview({
    message:
      `音频在第 ${preview.segmentIndex + 1} 段起点前或起点处已结束 ` +
      `（${formatMs(preview.startMs)}）；无法从本段起点试听。`,
    state: "unavailable",
    pause: true,
  });
  return true;
}

function startSegmentPreview(card, segment) {
  const bindingBlocker = audioBindingNavigationBlocker();
  if (bindingBlocker) {
    setPreviewState(bindingBlocker, "failed");
    return;
  }
  if (!audioFile) {
    setPreviewState("请先选择合成音频。", "failed");
    return;
  }
  if (
    segmentPreview?.card === card
    && segmentPreview?.segmentIndex === segment.segmentIndex
    && previewIsCurrent(segmentPreview)
  ) {
    stopSegmentPreview({
      message: `已停止第 ${segment.segmentIndex + 1} 段试听。`,
    });
    return;
  }

  const player = $("player");
  const knownDurationMs = Number.isFinite(Number(player.duration))
    ? Math.max(0, Math.floor(Number(player.duration) * 1000))
    : undefined;
  if (
    knownDurationMs !== undefined
    && knownDurationMs <= segment.expectedStartMs
  ) {
    stopSegmentPreview();
    setPreviewState(
      `音频在第 ${segment.segmentIndex + 1} 段起点前或起点处已结束 ` +
      `（${formatMs(segment.expectedStartMs)}）；无法从本段起点试听。`,
      "unavailable",
    );
    return;
  }
  stopSegmentPreview();
  const preview = {
    generation: ++segmentPreviewGeneration,
    audio: player,
    audioFile,
    audioGeneration: audioGeneration.current(),
    sourceGeneration: sourceGeneration.current(),
    templateGeneration,
    segmentIndex: segment.segmentIndex,
    startMs: segment.expectedStartMs,
    endMs: segment.expectedEndMs,
    currentSrc: player.currentSrc || player.src,
    card,
    button: previewButtons.get(segment.segmentIndex),
  };
  segmentPreview = preview;
  expectedPreviewSeek = preview;
  const durationMs = previewDurationMs(preview);
  setPreviewState(
    `正在试听第 ${segment.segmentIndex + 1} 段 ` +
    `${formatMs(segment.expectedStartMs)}–${formatMs(segment.expectedEndMs)}；` +
    (durationMs !== undefined && durationMs < segment.expectedEndMs
      ? "音频短于本段目标结束，将在媒体实际结束处停止，不宣称到达段尾。"
      : "到达段尾将自动暂停。"),
    "playing",
  );
  syncSegmentPreviewButtons();

  try {
    if (rejectPreviewBeforeStartIfAudioIsTooShort(preview)) return;
    seekAudioToSegment(player, segment.expectedStartMs, {
      isCurrent: () => previewIsCurrent(preview),
    });
    const playResult = player.play();
    Promise.resolve(playResult)
      .then(() => {
        if (!previewIsCurrent(preview)) return;
        if (rejectPreviewBeforeStartIfAudioIsTooShort(preview)) return;
        setPreviewState(
          `正在试听第 ${segment.segmentIndex + 1} 段；` +
          "到达段尾将自动暂停。",
          "playing",
        );
      })
      .catch(() => {
        if (!previewIsCurrent(preview)) return;
        stopSegmentPreview({
          message: "浏览器未允许开始试听；校对稿和导出状态未改变。",
          state: "failed",
          pause: false,
        });
      });
  } catch {
    stopSegmentPreview({
      message: "无法开始本段试听；校对稿和导出状态未改变。",
      state: "failed",
      pause: true,
    });
  }
}

function onPlaybackTimeUpdate() {
  maybeCompleteSegmentPreview();
  schedulePlaybackIndicator();
}

function onPlaybackSeeking() {
  const preview = segmentPreview;
  if (!preview) {
    expectedPreviewSeek = undefined;
    return;
  }
  const player = preview.audio;
  const currentMs = Math.max(
    0,
    Math.floor(Number(player.currentTime) * 1000),
  );
  if (
    expectedPreviewSeek === preview
    && Math.abs(currentMs - preview.startMs) <= 50
  ) {
    expectedPreviewSeek = undefined;
    return;
  }
  expectedPreviewSeek = undefined;
  stopSegmentPreview({
    message: "检测到手动跳转；本段试听已停止。",
  });
}

function onPlaybackPause() {
  const preview = segmentPreview;
  if (
    preview
    && previewIsCurrent(preview)
    && previewMediaMatches(preview)
    && preview.audio.paused === true
  ) {
    stopSegmentPreview({
      message: "播放已手动暂停；本段试听已停止。",
      pause: false,
    });
  }
  schedulePlaybackIndicator();
}

function onPlaybackEnded() {
  const preview = segmentPreview;
  if (
    preview
    && previewIsCurrent(preview)
    && previewMediaMatches(preview)
    && preview.audio.ended === true
  ) {
    const currentMs = Math.max(
      0,
      Math.floor(Number(preview.audio.currentTime) * 1000),
    );
    if (currentMs <= preview.startMs) {
      stopSegmentPreview({
        message:
          `音频在第 ${preview.segmentIndex + 1} 段起点前或起点处已结束；` +
          "未能试听本段。",
        state: "unavailable",
        pause: false,
      });
    } else if (currentMs < preview.endMs) {
      stopSegmentPreview({
        message:
          `音频在第 ${preview.segmentIndex + 1} 段目标结束前已自然结束；` +
          "未到字幕段尾。",
        state: "unavailable",
        pause: false,
      });
    } else {
      stopSegmentPreview({
        message:
          `音频已自然结束（播放头 ${formatMs(currentMs)}）；` +
          "未执行字幕段尾自动暂停。",
        state: "completed",
        pause: false,
      });
    }
  }
  schedulePlaybackIndicator();
}

function onPlaybackEmptied() {
  const player = $("player");
  // Source replacement already invalidates and pauses the exact preview owner
  // before changing src. A queued `emptied` from the old load therefore cannot
  // be attributed to a newer active preview by looking at current state.
  if (segmentPreview) return;
  if (player.readyState === 0) {
    resetPlaybackIndicator("尚无当前音频时间。");
  }
}

function syncButtons() {
  syncAudioBindingControls();
  const ready = Boolean(audioFile && sourceFile && sourceBase64 && template);
  const resumeReady = Boolean(sourceBase64);
  $("download-corrected").disabled = !ready;
  $("download-export").disabled = !ready;
  $("resume-file").disabled = !resumeReady;
  $("resume-pick").disabled = !resumeReady;
  const keywordReady = Boolean(audioFile && template);
  $("keyword-previous").disabled = !keywordReady;
  $("keyword-next").disabled = !keywordReady;
  const player = $("player");
  const locateReady = Boolean(
    audioFile
    && playbackIndex
    && template
    && audioBindingNavigationAllowed()
    && player.readyState > 0
    && Number.isFinite(Number(player.currentTime)),
  );
  $("locate-current").disabled = !locateReady;
  if (!template) {
    setLocateCurrentState(
      "先选择有效的分段 JSON；之后可按实际播放时间定位到当前段。",
    );
  } else if (!audioFile) {
    setLocateCurrentState(
      "先选择合成音频并等待元数据；之后可按实际时间定位当前段。",
    );
  } else if (!audioBindingNavigationAllowed()) {
    setLocateCurrentState(
      audioBindingNavigationBlocker(),
      "failed",
    );
  } else if (player.readyState === 0) {
    setLocateCurrentState(
      "等待音频元数据和当前播放时间；尚不能定位。",
    );
  }
}

function locateCurrentPlaybackSegment() {
  const player = $("player");
  if (!template || !playbackIndex) {
    setLocateCurrentState(
      "当前没有有效分段；未定位任何片段。",
      "failed",
    );
    return;
  }
  if (!audioFile) {
    setLocateCurrentState(
      "尚未选择音频；未定位任何片段。",
      "failed",
    );
    return;
  }
  const bindingBlocker = audioBindingNavigationBlocker();
  if (bindingBlocker) {
    setLocateCurrentState(bindingBlocker, "failed");
    return;
  }
  if (player.readyState === 0 || !Number.isFinite(Number(player.currentTime))) {
    setLocateCurrentState(
      "当前播放时间尚不可用；未定位任何片段。",
      "failed",
    );
    return;
  }

  const sourceBinding = sourceGeneration.current();
  const templateBinding = templateGeneration;
  const audioBinding = audioGeneration.current();
  const selectedAudio = audioFile;
  const currentTimeMs = Math.max(
    0,
    Math.floor(Number(player.currentTime) * 1000),
  );
  const segment = locatePlaybackSegment(playbackIndex, currentTimeMs);
  if (!segment) {
    setLocateCurrentState(
      `播放头 ${formatMs(currentTimeMs)} 位于字幕段之间的空隙；未移动校对位置。`,
      "gap",
    );
    return;
  }

  const card = segmentCards.get(segment.segmentIndex);
  const textarea = card?.querySelector?.(
    `textarea[data-segment-index="${segment.segmentIndex}"]`,
  );
  if (
    !card
    || !textarea
    || !sourceGeneration.isCurrent(sourceBinding)
    || templateGeneration !== templateBinding
    || !audioGeneration.isCurrent(audioBinding)
    || audioFile !== selectedAudio
  ) {
    setLocateCurrentState(
      "当前来源、分段或音频已经变化；未定位旧片段。",
      "failed",
    );
    return;
  }

  if (typeof textarea.focus === "function") {
    textarea.scrollIntoView?.({block: "center", inline: "nearest"});
    try {
      textarea.focus({preventScroll: true});
    } catch {
      textarea.focus();
    }
  }
  setLocateCurrentState(
    `已定位播放头 ${formatMs(currentTimeMs)} 所在第 ${segment.segmentIndex + 1} 段；可直接编辑。`,
    "active",
  );
}

function sourceIdentityText() {
  if (sourceProvenance?.sourceKind === "whisper.cpp-json") {
    return (
      "whisper.cpp 原文语言 · " +
      `原始 JSON SHA ${sourceProvenance.rawSourceSha256.slice(0, 12)}… · ` +
      `规范分段 SHA ${sourceProvenance.normalizedSegmentJsonSha256.slice(0, 12)}…`
    );
  }
  return `分段 JSON · SHA ${template.sourceSha256.slice(0, 12)}…`;
}

function prepareFailureText(body) {
  if (body.code === "whisper_translation_unsupported") {
    return "该 whisper.cpp JSON 是英文译文；当前不能把它冒充为原文导入。";
  }
  if (body.code === "whisper_translation_status_invalid") {
    return "无法确认该 whisper.cpp JSON 是原文还是译文，已拒绝导入。";
  }
  return `${body.code ?? "prepare_failed"}: ${body.message ?? "failed"}`;
}

function exportIdentityText(result) {
  if (result.sourceKind === "whisper.cpp-json") {
    return (
      `原始 JSON SHA ${result.rawSourceSha256.slice(0, 12)}…；` +
      `校正绑定 SHA ${result.sourceSha256.slice(0, 12)}…`
    );
  }
  return `来源 SHA ${result.sourceSha256.slice(0, 12)}…`;
}

function clearKeywordMatches() {
  for (const card of segmentCards.values()) {
    delete card.dataset.keywordMatch;
  }
}

function resetKeywordNavigation(message) {
  keywordIntentGeneration += 1;
  clearKeywordMatches();
  keywordMatches = [];
  keywordCurrentSegmentIndex = undefined;
  keywordQuery = "";
  $("keyword-state").textContent = message;
  $("keyword-state").dataset.state = "idle";
  syncButtons();
}

function navigateKeyword(direction) {
  if (!template || !audioFile) {
    $("keyword-state").textContent =
      "选择有效的文字稿 JSON 和合成音频后可使用关键词定位。";
    $("keyword-state").dataset.state = "failed";
    return;
  }
  let matches;
  let normalized;
  try {
    normalized = $("keyword-query").value.trim().toLocaleLowerCase();
    matches = findKeywordMatches(
      template.corrections,
      $("keyword-query").value,
    );
  } catch (error) {
    clearKeywordMatches();
    keywordMatches = [];
    keywordCurrentSegmentIndex = undefined;
    keywordQuery = "";
    $("keyword-state").textContent = error.message === "Keyword is required."
      ? "请输入要定位的关键词。"
      : `关键词查找失败：${error.message}`;
    $("keyword-state").dataset.state = "failed";
    return;
  }
  const priorOrdinal = keywordQuery === normalized
    ? matches.findIndex(
      (match) => match.segmentIndex === keywordCurrentSegmentIndex,
    )
    : -1;
  const ordinal = selectKeywordMatch(matches, priorOrdinal, direction);
  if (ordinal < 0) {
    if (matches.length === 0) {
      clearKeywordMatches();
      keywordMatches = matches;
      keywordCurrentSegmentIndex = undefined;
      keywordQuery = normalized;
      $("keyword-state").textContent =
        `没有找到“${$("keyword-query").value.trim()}”。`;
      $("keyword-state").dataset.state = "not-found";
      return;
    }
    $("keyword-state").textContent = direction > 0
      ? `已经是最后一个匹配（${matches.length}/${matches.length}）。`
      : `已经是第一个匹配（1/${matches.length}）。`;
    $("keyword-state").dataset.state = "boundary";
    return;
  }

  clearKeywordMatches();
  keywordMatches = matches;
  keywordCurrentSegmentIndex = matches[ordinal].segmentIndex;
  keywordQuery = normalized;
  const segment = matches[ordinal];
  const card = segmentCards.get(segment.segmentIndex);
  if (card) {
    card.dataset.keywordMatch = "current";
    card.scrollIntoView?.({block: "nearest"});
  }
  const bindingBlocker = audioBindingNavigationBlocker();
  if (bindingBlocker) {
    keywordIntentGeneration += 1;
    $("keyword-state").textContent =
      `匹配 ${ordinal + 1}/${matches.length}：第 ${segment.segmentIndex + 1} 段已标出；` +
      `${bindingBlocker} 未跳转音频。`;
    $("keyword-state").dataset.state = "failed";
    return;
  }
  const generation = audioGeneration.current();
  const sourceIntent = sourceGeneration.current();
  const keywordIntent = ++keywordIntentGeneration;
  const selectedAudio = audioFile;
  const seek = seekAudioToSegment($("player"), segment.startMs, {
    isCurrent: () =>
      keywordIntentGeneration === keywordIntent
      && sourceGeneration.isCurrent(sourceIntent)
      && audioGeneration.isCurrent(generation)
      && audioFile === selectedAudio,
  });
  $("keyword-state").textContent =
    `匹配 ${ordinal + 1}/${matches.length}：第 ${segment.segmentIndex + 1} 段 · ${formatMs(segment.startMs)}` +
    (seek.deferred
      ? "；音频元数据加载后定位。播放状态未改变。"
      : "；已定位。播放状态未改变。");
  $("keyword-state").dataset.state = "matched";
}

function renderSegments() {
  stopSegmentPreview();
  setLocateCurrentState(
    template
      ? "点击“定位当前播放段”会按此刻播放头定位并聚焦当前校对段；不会 seek 或播放。"
      : "先选择有效的分段 JSON；之后可按实际播放时间定位到当前段。",
  );
  const container = $("segments");
  container.replaceChildren();
  segmentCards = new Map();
  previewButtons = new Map();
  seekButtons = new Map();
  resetKeywordNavigation("输入关键词后可定位到匹配片段。");
  if (!template) {
    playbackIndex = undefined;
    resetPlaybackIndicator("先选择有效的分段 JSON 或 whisper.cpp JSON。");
    $("review-state").textContent =
      "先选择有效的分段 JSON 或 whisper.cpp JSON。";
    syncButtons();
    return;
  }
  playbackIndex = buildPlaybackSegmentIndex(template.corrections);
  currentPlaybackKey = undefined;
  for (const segment of template.corrections) {
    const sourceBinding = sourceGeneration.current();
    const templateBinding = templateGeneration;
    const templateAtRender = template;
    const card = document.createElement("article");
    card.className = "segment";
    const cardIsCurrent = () =>
      sourceGeneration.isCurrent(sourceBinding)
      && templateGeneration === templateBinding
      && template === templateAtRender
      && segmentCards.get(segment.segmentIndex) === card;
    const header = document.createElement("div");
    header.className = "segment-header";
    const seek = document.createElement("button");
    seek.type = "button";
    seek.className = "seek";
    seek.textContent = `第 ${segment.segmentIndex + 1} 段 · ${formatMs(segment.expectedStartMs)}`;
    seek.setAttribute(
      "aria-label",
      `定位到第 ${segment.segmentIndex + 1} 段，${formatMs(segment.expectedStartMs)}`,
    );
    seek.onclick = () => {
      if (!cardIsCurrent()) return;
      const bindingBlocker = audioBindingNavigationBlocker();
      if (bindingBlocker) {
        setStatus(bindingBlocker, "failed");
        return;
      }
      if (!audioFile) {
        setStatus("请先选择合成音频。", "failed");
        return;
      }
      const generation = audioGeneration.current();
      const selectedAudio = audioFile;
      const result = seekAudioToSegment(
        $("player"),
        segment.expectedStartMs,
        {
          isCurrent: () =>
            cardIsCurrent()
            && audioGeneration.isCurrent(generation)
            && audioFile === selectedAudio,
        },
      );
      setStatus(
        result.deferred
          ? `音频元数据加载后将定位到 ${formatMs(segment.expectedStartMs)}。`
          : `已定位到第 ${segment.segmentIndex + 1} 段；播放状态未改变。`,
        "info",
      );
    };
    seekButtons.set(segment.segmentIndex, seek);
    segmentCards.set(segment.segmentIndex, card);
    const textarea = document.createElement("textarea");
    const originalText = typeof segment.expectedText === "string"
      ? segment.expectedText
      : "";
    textarea.value = segment.correctedText;
    textarea.dataset.segmentIndex = String(segment.segmentIndex);
    textarea.setAttribute(
      "aria-label",
      `第 ${segment.segmentIndex + 1} 段校对文本`,
    );
    const originalPanel = document.createElement("div");
    originalPanel.id = `segment-original-${segment.segmentIndex}`;
    originalPanel.className = "segment-original";
    originalPanel.hidden = true;
    originalPanel.setAttribute(
      "aria-label",
      `第 ${segment.segmentIndex + 1} 段已核验原文`,
    );
    const originalPre = document.createElement("pre");
    originalPre.textContent = originalText;
    const emptyOriginal = document.createElement("p");
    emptyOriginal.className = "segment-original-empty";
    emptyOriginal.textContent = "本段原文为空。";
    emptyOriginal.hidden = originalText.length > 0;
    originalPanel.append(originalPre, emptyOriginal);

    const originalToggle = document.createElement("button");
    originalToggle.type = "button";
    originalToggle.className = "secondary segment-original-toggle";
    originalToggle.textContent = "查看原文";
    originalToggle.setAttribute("aria-expanded", "false");
    originalToggle.setAttribute("aria-controls", originalPanel.id);
    originalToggle.setAttribute(
      "aria-label",
      `查看第 ${segment.segmentIndex + 1} 段原文`,
    );

    const restore = document.createElement("button");
    restore.type = "button";
    restore.className = "secondary segment-restore";
    restore.textContent = "恢复到原文";
    restore.setAttribute(
      "aria-label",
      `将第 ${segment.segmentIndex + 1} 段恢复到原文`,
    );

    const undoRestore = document.createElement("button");
    undoRestore.type = "button";
    undoRestore.className = "secondary segment-restore-undo";
    undoRestore.textContent = "撤销恢复";
    undoRestore.hidden = true;
    undoRestore.setAttribute(
      "aria-label",
      `撤销第 ${segment.segmentIndex + 1} 段刚才的原文恢复`,
    );
    const preview = document.createElement("button");
    preview.type = "button";
    preview.className = "secondary segment-preview";
    preview.textContent = "仅试听本段";
    preview.setAttribute("aria-pressed", "false");
    preview.setAttribute(
      "aria-label",
      `仅试听第 ${segment.segmentIndex + 1} 段，到段尾自动暂停`,
    );
    let restoreUndo;

    const syncRestore = () => {
      restore.disabled =
        !cardIsCurrent()
        || textarea.value === originalText;
      const canUndo = cardIsCurrent() && restoreUndo !== undefined;
      undoRestore.hidden = restoreUndo === undefined;
      undoRestore.disabled = !canUndo;
    };
    const applyCurrentText = (value, statusText, writeDom = false) => {
      if (writeDom) textarea.value = value;
      segment.correctedText = value;
      updateSegmentDraftProtection(segment.segmentIndex, value);
      draftRevision += 1;
      resetKeywordNavigation("校对文本已修改；旧关键词命中已清除，请重新查找。");
      setStatus(statusText, "dirty");
      if (currentPlaybackKey === `segment:${segment.segmentIndex}`) {
        updatePlaybackIndicator(true);
      }
      syncRestore();
    };

    originalToggle.onclick = () => {
      if (!cardIsCurrent()) return;
      originalPanel.hidden = !originalPanel.hidden;
      originalToggle.textContent = originalPanel.hidden
        ? "查看原文"
        : "隐藏原文";
      originalToggle.setAttribute(
        "aria-expanded",
        originalPanel.hidden ? "false" : "true",
      );
    };
    restore.onclick = () => {
      if (!cardIsCurrent() || textarea.value === originalText) {
        syncRestore();
        return;
      }
      const accepted = typeof window.confirm === "function"
        ? window.confirm(
          `将第 ${segment.segmentIndex + 1} 段恢复为已核验原文。` +
          "这会替换该段当前校对文字，其他段保持原样；继续吗？",
        )
        : false;
      if (!accepted) {
        setStatus(
          `已取消恢复第 ${segment.segmentIndex + 1} 段；当前草稿保持不变。`,
          "info",
        );
        return;
      }
      if (!cardIsCurrent()) return;
      restoreUndo = {
        before: textarea.value,
        after: originalText,
      };
      applyCurrentText(
        originalText,
        `第 ${segment.segmentIndex + 1} 段已恢复为原文；该变化尚未导出，可点击“撤销恢复”。`,
        true,
      );
      textarea.focus?.();
      textarea.setSelectionRange?.(originalText.length, originalText.length);
    };
    undoRestore.onclick = () => {
      if (!cardIsCurrent() || restoreUndo === undefined) {
        syncRestore();
        return;
      }
      const priorText = restoreUndo.before;
      restoreUndo = undefined;
      applyCurrentText(
        priorText,
        `已撤销第 ${segment.segmentIndex + 1} 段的原文恢复；当前变化尚未导出。`,
        true,
      );
      textarea.focus?.();
      textarea.setSelectionRange?.(priorText.length, priorText.length);
    };
    preview.onclick = () => {
      if (!cardIsCurrent()) return;
      startSegmentPreview(card, segment);
    };
    textarea.oninput = () => {
      if (!cardIsCurrent()) return;
      restoreUndo = undefined;
      applyCurrentText(
        textarea.value,
        "校对文本已修改；导出时重新校验来源、时间与原文。",
      );
    };
    syncRestore();
    previewButtons.set(segment.segmentIndex, preview);
    header.append(seek, originalToggle, restore, undoRestore, preview);
    card.append(header, textarea, originalPanel);
    container.append(card);
  }
  $("review-state").textContent =
    `${template.corrections.length} 段已加载；${sourceIdentityText()}。`;
  setStatus("分段已加载。选择音频后可单击任一段定位。", "ready");
  syncSegmentPreviewButtons();
  syncAudioBindingControls();
  schedulePlaybackIndicator();
  syncButtons();
}

async function loadSegments() {
  const input = $("segments-file");
  const file = input.files?.[0];
  const generation = sourceCandidateGeneration.begin();
  if (!file) {
    sourceCandidateName = undefined;
    setSourceSelectionState();
    setStatus(
      sourceFile
        ? "未选择新候选；当前来源与校对草稿保持不变。"
        : "尚未选择分段 JSON 或 whisper.cpp JSON。",
      "info",
    );
    return;
  }
  input.value = "";
  sourceCandidateName = file.name;
  const activeBinding = captureActiveSourceBinding();
  setSourceSelectionState("核验中");
  setStatus(
    sourceFile
      ? `正在核验候选 ${file.name}；当前来源和草稿尚未替换。`
      : "正在校验文字稿 JSON…",
    "info",
  );
  try {
    const bytes = new Uint8Array(await file.arrayBuffer());
    if (!sourceCandidateGeneration.isCurrent(generation)) return;
    if (!activeSourceBindingIsCurrent(activeBinding)) {
      rejectCandidateAfterSessionChange(file.name);
      return;
    }
    const candidateBase64 = bytesToBase64(bytes);
    if (sourceBase64 === candidateBase64) {
      setSourceSelectionState("与当前字节相同，未替换");
      setStatus(
        "所选文件与当前来源字节相同；当前草稿、续校文件名和导出身份保持不变。",
        "info",
      );
      return;
    }
    const result = await fetch("/api/prepare", {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: bytes,
    });
    if (!sourceCandidateGeneration.isCurrent(generation)) return;
    const body = await result.json();
    if (!sourceCandidateGeneration.isCurrent(generation)) return;
    if (!activeSourceBindingIsCurrent(activeBinding)) {
      rejectCandidateAfterSessionChange(file.name);
      return;
    }
    if (!result.ok) throw Error(prepareFailureText(body));
    if (!activeSourceBindingIsCurrent(activeBinding)) {
      rejectCandidateAfterSessionChange(file.name);
      return;
    }
    if (
      sourceFile
      && draftDirty
      && (
        typeof window.confirm !== "function"
        || !window.confirm(
          "当前会话有校对内容。载入候选文字稿会关闭当前会话并清除这些编辑；继续吗？",
        )
      )
    ) {
      setSourceSelectionState("已取消，当前未替换");
      setStatus(
        "已取消切换文字稿；当前来源、校对草稿、续校文件名和导出身份保持不变。",
        "info",
      );
      return;
    }
    if (
      !sourceCandidateGeneration.isCurrent(generation)
      || !activeSourceBindingIsCurrent(activeBinding)
    ) return;
    if (segmentPreview) {
      stopSegmentPreview({
        message: "分段来源已更换；试听已停止。",
      });
    }
    sourceGeneration.begin();
    resumeGeneration.begin();
    resetResumeFileStatus();
    draftRevision += 1;
    draftDirty = false;
    sourceFile = file;
    sourceBase64 = candidateBase64;
    template = body.template;
    templateGeneration += 1;
    resetAudioBindingForSource(body.audioBinding);
    replaceRecoverableSegmentSnapshot(template.corrections);
    if (segmentPreview) {
      stopSegmentPreview({
        message: "续校文字稿已载入；试听已停止。",
      });
    }
    sourceProvenance = {
      sourceKind: body.sourceKind,
      rawSourceSha256: body.rawSourceSha256,
      normalizedSegmentJsonSha256: body.normalizedSegmentJsonSha256,
      audioBinding: body.audioBinding ?? null,
    };
    sourceCandidateName = undefined;
    setSourceSelectionState();
    renderSegments();
    if (sourceAudioBinding) startAudioBindingVerification();
    setStatus("候选文字稿已核验并载入；当前会话从该来源重新开始。", "ready");
  } catch (error) {
    if (!sourceCandidateGeneration.isCurrent(generation)) return;
    if (!activeSourceBindingIsCurrent(activeBinding)) {
      rejectCandidateAfterSessionChange(file.name);
      return;
    }
    setSourceSelectionState("无法载入，当前未替换");
    setStatus(
      sourceFile
        ? `候选文字稿加载失败：${error.message}；当前来源和草稿保持不变。`
        : `文字稿加载失败：${error.message}`,
      "failed",
    );
  }
}

async function loadCorrections() {
  const input = $("resume-file");
  const file = input.files?.[0];
  if (!file) return;
  const generation = resumeGeneration.begin();
  const sourceIntent = sourceGeneration.current();
  input.value = "";
  if (!sourceFile || !sourceBase64 || !template) {
    setStatus("请先选择原始分段 JSON 或 whisper.cpp JSON。", "failed");
    return;
  }
  if (
    draftDirty
    && (
      typeof window.confirm !== "function"
      || !window.confirm(
        "当前有尚未导出的编辑。载入旧校正稿会替换当前草稿；继续吗？",
      )
    )
  ) {
    setStatus("已取消载入校正稿；当前草稿保持不变。", "info");
    return;
  }

  const revision = draftRevision;
  setStatus("正在核对校正稿来源、段数与时间…");
  try {
    const bytes = new Uint8Array(await file.arrayBuffer());
    if (
      !resumeGeneration.isCurrent(generation)
      || !sourceGeneration.isCurrent(sourceIntent)
    ) return;
    const result = await fetch("/api/resume", {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({
        sourceBase64,
        correctionBase64: bytesToBase64(bytes),
      }),
    });
    const body = await result.json();
    if (
      !resumeGeneration.isCurrent(generation)
      || !sourceGeneration.isCurrent(sourceIntent)
    ) return;
    if (!result.ok) {
      throw Error(`${body.code ?? "resume_failed"}: ${body.message ?? "failed"}`);
    }
    if (
      JSON.stringify(body.audioBinding ?? null)
      !== JSON.stringify(sourceAudioBinding ?? null)
    ) {
      throw Error("resume_audio_binding_changed");
    }
    if (draftRevision !== revision) {
      setStatus(
        "等待校正稿期间草稿发生了新编辑；旧校正稿未覆盖当前内容。",
        "info",
      );
      return;
    }

    sourceProvenance = {
      sourceKind: body.sourceKind,
      rawSourceSha256: body.rawSourceSha256,
      normalizedSegmentJsonSha256: body.normalizedSegmentJsonSha256,
      audioBinding: sourceAudioBinding ?? null,
    };
    template = body.template;
    templateGeneration += 1;
    replaceRecoverableSegmentSnapshot(template.corrections);
    draftRevision += 1;
    renderSegments();
    setResumeFileStatus(file.name);
    setStatus(
      `已载入旧校正稿并应用 ${body.correctionsApplied} 处文字修订；时间与原始来源保持不变。`,
      "passed",
    );
  } catch (error) {
    if (
      !resumeGeneration.isCurrent(generation)
      || !sourceGeneration.isCurrent(sourceIntent)
    ) return;
    setStatus(`载入校正稿失败：${error.message}；当前草稿保持不变。`, "failed");
  }
}

function audioBindingAttemptIsCurrent(attempt) {
  return audioGeneration.isCurrent(attempt.audioGeneration)
    && audioBindingGeneration.isCurrent(attempt.bindingGeneration)
    && sourceGeneration.isCurrent(attempt.sourceGeneration)
    && audioFile === attempt.file
    && sourceFile === attempt.sourceFile
    && sourceAudioBinding === attempt.binding;
}

async function verifySelectedAudioBinding(attempt) {
  setAudioBindingState("verifying");
  try {
    const actualLengthBytes = Number(attempt.file.size);
    if (
      !Number.isSafeInteger(actualLengthBytes)
      || actualLengthBytes < 0
    ) {
      setAudioBindingState(
        "unavailable",
        "浏览器没有提供可核验的本地音频字节长度；试听和跳转已停用。",
      );
      return;
    }
    if (actualLengthBytes !== attempt.binding.lengthBytes) {
      setAudioBindingState(
        "mismatch",
        `期望 ${attempt.binding.lengthBytes} 字节，所选文件实际 ${actualLengthBytes} 字节。`,
      );
      return;
    }

    let identity = audioIdentityCache.get(attempt.file);
    if (identity === undefined) {
      const sha256 = await hashFileSha256(attempt.file, {
        chunkBytes: 1024 * 1024,
        signal: {
          get aborted() {
            return !audioBindingAttemptIsCurrent(attempt);
          },
        },
      });
      identity = {
        lengthBytes: actualLengthBytes,
        sha256,
      };
      audioIdentityCache.set(attempt.file, identity);
    }
    if (!audioBindingAttemptIsCurrent(attempt)) return;
    if (identity.sha256 !== attempt.binding.sha256) {
      setAudioBindingState(
        "mismatch",
        `期望 SHA ${shortSha256(attempt.binding.sha256)}，` +
        `所选文件实际 SHA ${shortSha256(identity.sha256)}。`,
      );
      return;
    }
    verifiedAudioIdentity = identity;
    setAudioBindingState("verified");
  } catch (error) {
    if (
      error?.name === "AbortError"
      || !audioBindingAttemptIsCurrent(attempt)
    ) return;
    setAudioBindingState(
      "unavailable",
      `读取或计算所选音频时失败：${error?.message ?? "unknown"}。`,
    );
  }
}

function startAudioBindingVerification() {
  verifiedAudioIdentity = undefined;
  if (!sourceAudioBinding) {
    setAudioBindingState("unbound");
    return;
  }
  if (!audioFile) {
    setAudioBindingState(
      "waiting",
      "合并稿声明了参考音频身份；请选择对应本地音频。",
    );
    return;
  }
  const attempt = {
    file: audioFile,
    sourceFile,
    binding: sourceAudioBinding,
    audioGeneration: audioGeneration.current(),
    bindingGeneration: audioBindingGeneration.current(),
    sourceGeneration: sourceGeneration.current(),
  };
  void verifySelectedAudioBinding(attempt);
}

function loadAudio() {
  const generation = audioGeneration.begin();
  audioBindingGeneration.begin();
  const file = $("audio-file").files?.[0];
  const player = $("player");
  if (segmentPreview) {
    stopSegmentPreview({
      message: "音频已更换；试听已停止。",
    });
  }
  cancelDeferredAudioSeek(player);
  audioFile = undefined;
  resetKeywordNavigation("音频已更换；旧关键词定位已清除。");
  if (audioUrl) {
    URL.revokeObjectURL(audioUrl);
    audioUrl = undefined;
  }
  player.removeAttribute("src");
  player.load();
  if (!file) {
    resetPlaybackIndicator("尚未选择音频。");
    audioMetadataDescription = "尚未选择音频。";
    if (sourceAudioBinding) {
      setAudioBindingState(
        "waiting",
        "合并稿声明了参考音频身份；请选择对应本地音频。",
      );
    } else {
      setAudioBindingState("unbound");
    }
    syncButtons();
    return;
  }
  audioFile = file;
  audioMetadataDescription = `已选择 ${file.name}；使用下方控件播放或暂停。`;
  audioUrl = URL.createObjectURL(file);
  player.src = audioUrl;
  player.load();
  resetPlaybackIndicator(`已选择 ${file.name}；等待音频时间。`);
  player.addEventListener(
    "loadedmetadata",
    () => {
      if (!audioGeneration.isCurrent(generation) || audioFile !== file) return;
      const duration = Number.isFinite(player.duration)
        ? `${player.duration.toFixed(2)} 秒`
        : "未知";
      audioMetadataDescription =
        `音频已就绪，时长 ${duration}；播放和暂停仍由你操作。`;
      renderAudioStatus();
      setLocateCurrentState(
        "音频时间已就绪；可定位当前播放段。",
      );
      schedulePlaybackIndicator();
      syncButtons();
    },
    {once: true},
  );
  renderAudioStatus();
  if (sourceAudioBinding) startAudioBindingVerification();
  syncButtons();
}

function captureCurrentExport() {
  if (!audioFile || !sourceFile || !sourceBase64 || !template) {
    throw Error("Select both audio and a valid segments JSON first.");
  }
  const snapshot = captureExportSnapshot({
    sourceFile,
    sourceBase64,
    template,
    format: $("format").value,
    generation: sourceGeneration.current(),
  });
  snapshot.templateGeneration = templateGeneration;
  for (const segment of snapshot.corrections.corrections) {
    const textarea = $("segments").querySelector(
      `textarea[data-segment-index="${segment.segmentIndex}"]`,
    );
    if (textarea) segment.correctedText = textarea.value;
  }
  return snapshot;
}

function currentCorrectionsDocument() {
  if (!template) return undefined;
  const current = structuredClone(template);
  for (const segment of current.corrections) {
    const textarea = $("segments").querySelector(
      `textarea[data-segment-index="${segment.segmentIndex}"]`,
    );
    if (textarea) segment.correctedText = textarea.value;
  }
  return current;
}

function snapshotStillMatchesCurrentDraft(snapshot) {
  return snapshot.templateGeneration === templateGeneration
    && JSON.stringify(currentCorrectionsDocument())
      === JSON.stringify(snapshot.corrections);
}

async function requestExport(snapshot) {
  const response = await fetch("/api/export", {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: snapshot.sourceBase64,
      corrections: snapshot.corrections,
      format: snapshot.format,
    }),
  });
  const body = await response.json();
  if (!response.ok) throw Error(`${body.code ?? "export_failed"}: ${body.message ?? "failed"}`);
  return body;
}

function download(text, filename, type) {
  const url = URL.createObjectURL(new Blob([text], {type}));
  const anchor = document.createElement("a");
  anchor.href = url;
  anchor.download = filename;
  anchor.click();
  setTimeout(() => URL.revokeObjectURL(url), 1_000);
}

async function exportCorrected() {
  try {
    const snapshot = captureCurrentExport();
    const result = await requestExport(snapshot);
    if (!sourceGeneration.isCurrent(snapshot.generation)) {
      setStatus("分段来源已更换；旧校正稿结果已丢弃，请从当前来源重新导出。", "info");
      return;
    }
    const sameDraft = snapshotStillMatchesCurrentDraft(snapshot);
    const stem = safeDownloadStem(snapshot.sourceName);
    download(result.correctedJson, `${stem}.corrected.json`, "application/json");
    if (sameDraft) {
      replaceRecoverableSegmentSnapshot(
        snapshot.corrections.corrections,
      );
      draftRevision += 1;
      setStatus(
        `已发起下载校正 JSON；应用 ${result.correctionsApplied} 处修改，${exportIdentityText(result)}。磁盘落盘未经本页核验。`,
        "passed",
      );
    } else {
      setStatus(
        `已发起下载点击时快照，但它不匹配当前草稿；当前新编辑仍未导出，覆盖保护保留。${exportIdentityText(result)}`,
        "info",
      );
    }
  } catch (error) {
    setStatus(`校正稿导出失败：${error.message}`, "failed");
  }
}

async function exportFormatted() {
  try {
    const snapshot = captureCurrentExport();
    const result = await requestExport(snapshot);
    if (!sourceGeneration.isCurrent(snapshot.generation)) {
      setStatus("分段来源已更换；旧格式化结果已丢弃，请从当前来源重新导出。", "info");
      return;
    }
    const sameDraft = snapshotStillMatchesCurrentDraft(snapshot);
    const stem = safeDownloadStem(snapshot.sourceName);
    download(
      result.exportedText,
      `${stem}.corrected.${snapshot.format}`,
      "text/plain;charset=utf-8",
    );
    setStatus(
      sameDraft
        ? `已发起下载点击时 ${snapshot.format.toUpperCase()} 快照；字幕导出不解除续校覆盖保护。`
        : `已发起下载点击时 ${snapshot.format.toUpperCase()} 快照；当前稿已有后续编辑，覆盖保护保留。`,
      sameDraft ? "passed" : "info",
    );
  } catch (error) {
    setStatus(`格式化导出失败：${error.message}`, "failed");
  }
}

$("resume-pick").addEventListener("click", () => {
  const input = $("resume-file");
  if (!input.disabled) input.click();
});
$("segments-pick").addEventListener("click", () => {
  const input = $("segments-file");
  if (!input.disabled) input.click();
});
$("segments-file").addEventListener("change", () => void loadSegments());
$("resume-file").addEventListener("change", () => void loadCorrections());
$("audio-file").addEventListener("change", loadAudio);
$("keyword-query").addEventListener("input", () =>
  resetKeywordNavigation("关键词已修改；请重新查找下一或上一匹配。"));
$("keyword-query").addEventListener("keydown", (event) => {
  if (event.key !== "Enter") return;
  event.preventDefault();
  navigateKeyword(event.shiftKey ? -1 : 1);
});
$("keyword-previous").addEventListener("click", () => navigateKeyword(-1));
$("keyword-next").addEventListener("click", () => navigateKeyword(1));
$("locate-current").addEventListener(
  "click",
  locateCurrentPlaybackSegment,
);
$("player").addEventListener("timeupdate", onPlaybackTimeUpdate);
$("player").addEventListener("seeking", onPlaybackSeeking);
$("player").addEventListener("seeked", schedulePlaybackIndicator);
$("player").addEventListener("play", schedulePlaybackIndicator);
$("player").addEventListener("pause", onPlaybackPause);
$("player").addEventListener("ended", onPlaybackEnded);
$("player").addEventListener("emptied", onPlaybackEmptied);
$("download-corrected").addEventListener("click", () => void exportCorrected());
$("download-export").addEventListener("click", () => void exportFormatted());
function cleanupTranscriptReviewPage() {
  stopSegmentPreview({ pause: true });
  sourceCandidateGeneration.begin();
  sourceCandidateName = undefined;
  setSourceSelectionState();
  sourceGeneration.begin();
  audioGeneration.begin();
  audioBindingGeneration.begin();
  sourceAudioBinding = undefined;
  verifiedAudioIdentity = undefined;
  resumeGeneration.begin();
  setLocateCurrentState(
    "页面正在离开；当前定位入口已失效。",
  );
  if (audioUrl) {
    URL.revokeObjectURL(audioUrl);
    audioUrl = undefined;
  }
}
function handleTranscriptBeforeUnload(event) {
  if (!draftDirty) return;
  event.preventDefault();
  event.returnValue = "";
}
function syncBeforeUnloadGuard() {
  const needed = draftDirty;
  if (needed === beforeUnloadGuardAttached) return;
  if (needed) {
    window.addEventListener(
      "beforeunload",
      handleTranscriptBeforeUnload,
    );
    beforeUnloadGuardAttached = true;
  } else {
    window.removeEventListener(
      "beforeunload",
      handleTranscriptBeforeUnload,
    );
    beforeUnloadGuardAttached = false;
  }
}
window.addEventListener("pagehide", (event) => {
  if (event?.persisted === true) return;
  cleanupTranscriptReviewPage();
});

setResumeFileStatus();
setSourceSelectionState();
renderSegments();
fetch("/api/health")
  .then((response) => response.json())
  .then((health) => {
    $("review-id").textContent = `127.0.0.1 · Review ID ${health.reviewId}`;
  })
  .catch(() => {
    $("review-id").textContent = "127.0.0.1 · 本地服务不可用";
  });
