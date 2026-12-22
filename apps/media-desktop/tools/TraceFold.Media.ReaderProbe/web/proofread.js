import * as pdfjs from "/vendor/pdfjs/build/pdf.mjs";
import { createPageRequestGate } from "/app/proofread-state.js";
import {
  createPageDraftStore,
  listModifiedPages,
} from "/app/proofread-drafts.js";
import {
  collectPdfTextHighlightRects,
  createPdfTextRangeForItems,
  mapPdfTextSearchHitToItems,
  mapPdfTextSearchHitToItemsUsingUniqueLine,
  normalizeProofreadTextForTextarea,
  resolveProofreadSearchHitSelection,
  searchProofreadPages,
} from "/app/proofread-search.js";
import { composeProofreadText } from "/app/proofread-copy.js";
import {
  DEFAULT_ZOOM_PERCENT,
  normalizeZoomPercent,
  planCanvasDimensions,
  renderScaleForZoom,
} from "/app/proofread-zoom.js";

pdfjs.GlobalWorkerOptions.workerSrc = "/vendor/pdfjs/build/pdf.worker.mjs";

const $ = (id) => document.getElementById(id);
let sessionId = null;
let pages = [];
let currentPage = null;
let loadedPageNumber1 = null;
let pdfDocument = null;
let activeRenderTask = null;
let sourcePreviewRenderTask = null;
let loadGeneration = 0;
let exportInFlight = false;
let importInFlight = false;
let draftRevision = 0;
let loadedPdfSha256 = null;
let loadedExtractionSha256 = null;
let searchCorpusSessionId = null;
let searchCorpusPages = null;
let searchRequestGeneration = 0;
let searchInFlight = false;
let copyInFlight = false;
let corpusPreparationInFlight = false;
let proofreadCorpusRequest = null;
let sourceIntentGeneration = 0;
let sourceLoadPendingGeneration = null;
let zoomRequestGeneration = 0;
let modifiedPageNavigationGeneration = 0;
let pdfLocationGeneration = 0;
let pdfLocationIntent = null;
let currentRenderedPage = null;
let committedZoomPercent = DEFAULT_ZOOM_PERCENT;
let currentPdfFile = null;
let currentExtractionFile = null;
let currentExtractionGenerated = false;
const gate = createPageRequestGate();
const drafts = createPageDraftStore();
let shutdownInFlight = false;
let shutdownAccepted = false;
let recoverableDraftValues = new Map();
let singlePageRecoverableSnapshot = null;
const draftPagesWithoutSnapshot = new Set();
let currentDraftCount = 0;
let beforeUnloadGuardAttached = false;
let pageRestoreUndo = null;

function setStatus(text, state = "info") {
  $("status").textContent = text;
  $("status").dataset.state = state;
}
function setSourceState(text, state = "info") {
  $("source-state").textContent = text;
  $("source-state").dataset.state = state;
}
function sameFileIdentity(left, right) {
  return left === right;
}
function pendingFiles() {
  return {
    pdf: $("pdf-file").files?.[0] ?? null,
    extraction: $("extraction-file").files?.[0] ?? null,
  };
}
function selectionMatchesCurrent() {
  if (!sessionId) return false;
  const pending = pendingFiles();
  return sameFileIdentity(pending.pdf, currentPdfFile)
    && sameFileIdentity(pending.extraction, currentExtractionFile);
}
function sourceLabel(
  pdfFile,
  extractionFile,
  extractionGenerated = false,
) {
  const pdf = pdfFile?.name || "未命名 PDF";
  const extraction = extractionFile?.name
    || (extractionGenerated ? "PDF 自动提取" : "未选择提取 JSON");
  return `${pdf} + ${extraction}`;
}
function updateSourceState(state = "info") {
  const lines = [];
  if (sessionId) {
    lines.push(
      `正在校对：${sourceLabel(
        currentPdfFile,
        currentExtractionFile,
        currentExtractionGenerated,
      )}`,
    );
  }
  const pending = pendingFiles();
  if (
    pending.pdf
    || pending.extraction
    || (!sessionId && currentPdfFile)
  ) {
    if (!sessionId || !selectionMatchesCurrent()) {
      lines.push(
        `待载入：${sourceLabel(
          pending.pdf,
          pending.extraction,
          !pending.extraction,
        )}（尚未切换）`,
      );
    }
  }
  if (
    sourceLoadPendingGeneration !== null
    && sourceLoadPendingGeneration === sourceIntentGeneration
  ) {
    lines.push("正在核验待载入来源；当前校对未被替换。");
  }
  setSourceState(
    lines.length === 0 ? "尚未载入校对来源。" : lines.join("\n"),
    state,
  );
}
function handlePendingSourceSelection() {
  sourceIntentGeneration += 1;
  sourceLoadPendingGeneration = null;
  saveCurrentDraft();
  updateSourceState();
  if (sessionId) {
    if (selectionMatchesCurrent()) {
      setStatus(
        "所选来源与当前校对来源相同；当前会话和所有草稿保持不变。",
        "info",
      );
      return;
    }
    const draftCount = drafts.snapshot(sessionId).length;
    setStatus(
      `已选择待载入来源；当前校对会话和 ${draftCount} 页校对内容保持不变。` +
      "导出、复制和继续编辑仍作用于当前来源；确认切换时才会关闭该会话。",
      "info",
    );
  } else {
    setStatus(
      "已选择待载入来源；点击“载入并核验来源”开始核验。",
      "info",
    );
  }
}
function setPageState(text, state = "info") {
  $("page-state").textContent = text;
  $("page-state").dataset.state = state;
}
function setZoomState(text, state = "info") {
  $("zoom-state").textContent = text;
  $("zoom-state").dataset.state = state;
}
function selectedZoomPercent() {
  return normalizeZoomPercent(
    $("zoom-select").value,
    committedZoomPercent,
  );
}
function showViewportMessage(text) {
  invalidatePdfOriginalLocation();
  currentRenderedPage = null;
  $("pdf-viewport").replaceChildren(Object.assign(
    document.createElement("p"),
    { className: "empty", textContent: text },
  ));
}
function setStyleProperty(element, name, value) {
  if (typeof element.style?.setProperty === "function") {
    element.style.setProperty(name, value);
  } else {
    element.style[name] = value;
  }
}
function publishViewportCanvas(rendered, id, pageNumber1) {
  const canvas = rendered.canvas;
  const page = Object.assign(document.createElement("div"), {
    className: "pdfProofreadPage",
  });
  page.dataset.pageNumber1 = String(pageNumber1);
  page.style.width = `${rendered.dimensions.cssWidth}px`;
  page.style.height = `${rendered.dimensions.cssHeight}px`;
  setStyleProperty(page, "--scale-factor", String(rendered.viewport.scale));
  setStyleProperty(
    page,
    "--user-unit",
    String(rendered.viewport.userUnit || 1),
  );
  setStyleProperty(page, "--scale-round-x", "1px");
  setStyleProperty(page, "--scale-round-y", "1px");
  page.append(canvas);
  $("pdf-viewport").replaceChildren(page);
  currentRenderedPage = {
    sessionId: id,
    pageNumber1,
    wrapper: page,
    canvas,
    viewport: rendered.viewport,
    dimensions: rendered.dimensions,
    zoomPercent: rendered.zoomPercent,
    textLayerInfo: null,
    highlightLayer: null,
  };
  committedZoomPercent = normalizeZoomPercent(
    rendered.zoomPercent,
    DEFAULT_ZOOM_PERCENT,
  );
  $("zoom-select").value = String(committedZoomPercent);
  setZoomState(
    `原页预览 ${committedZoomPercent}%；滚动可查看整页。`,
    "passed",
  );
}

function setPdfLocationState(text, state = "info") {
  $("pdf-location-state").textContent = text;
  $("pdf-location-state").dataset.state = state;
}

function removeElement(parent, child) {
  if (!parent || !child) return;
  if (typeof child.remove === "function" && child.remove.length === 0) {
    child.remove();
    return;
  }
  const index = parent.children?.indexOf(child) ?? -1;
  if (index >= 0) parent.children.splice(index, 1);
}

function clearPdfHighlights(rendered = currentRenderedPage) {
  if (!rendered?.highlightLayer) return;
  removeElement(rendered.wrapper, rendered.highlightLayer);
  rendered.highlightLayer = null;
}

function clearPdfOriginalLocationVisuals() {
  const rendered = currentRenderedPage;
  if (!rendered) return;
  clearPdfHighlights(rendered);
  if (rendered.textLayerInfo) {
    removeElement(rendered.wrapper, rendered.textLayerInfo.container);
    rendered.textLayerInfo = null;
  }
}

function invalidatePdfOriginalLocation(
  message = "原页定位高亮已清除；可重新查找并定位。",
) {
  pdfLocationGeneration += 1;
  pdfLocationIntent = null;
  clearPdfOriginalLocationVisuals();
  setPdfLocationState(message);
}

function isPdfLocationIntentCurrent(intent, rendered = currentRenderedPage) {
  return Boolean(
    intent
    && pdfLocationIntent === intent
    && intent.generation === pdfLocationGeneration
    && intent.loadGeneration === loadGeneration
    && intent.sessionId === sessionId
    && intent.pageNumber1 === loadedPageNumber1
    && intent.draftRevision === draftRevision
    && rendered === currentRenderedPage
    && rendered?.sessionId === sessionId
    && rendered?.pageNumber1 === loadedPageNumber1
    && rendered?.zoomPercent === selectedZoomPercent()
  );
}

async function getPdfTextLayerInfo(pdfPage, rendered, intent) {
  if (
    rendered.textLayerInfo
    && rendered.textLayerInfo.zoomPercent === rendered.zoomPercent
  ) {
    return rendered.textLayerInfo;
  }
  if (typeof pdfjs.TextLayer !== "function") {
    return null;
  }
  const textContent = await pdfPage.getTextContent();
  if (!isPdfLocationIntentCurrent(intent, rendered)) return null;
  const container = Object.assign(document.createElement("div"), {
    className: "textLayer pdfProofreadTextLayer",
  });
  container.setAttribute("aria-hidden", "true");
  rendered.wrapper.append(container);
  try {
    const textLayer = new pdfjs.TextLayer({
      textContentSource: textContent,
      container,
      viewport: rendered.viewport,
    });
    await textLayer.render();
    if (!isPdfLocationIntentCurrent(intent, rendered)) {
      removeElement(rendered.wrapper, container);
      return null;
    }
    const info = {
      container,
      textLayer,
      textContent,
      zoomPercent: rendered.zoomPercent,
    };
    rendered.textLayerInfo = info;
    return info;
  } catch (error) {
    removeElement(rendered.wrapper, container);
    throw error;
  }
}

async function renderPdfOriginalLocation(intent) {
  const rendered = currentRenderedPage;
  if (!isPdfLocationIntentCurrent(intent, rendered)) return false;
  clearPdfHighlights(rendered);
  let pdfPage;
  let textLayerInfo;
  try {
    pdfPage = await pdfDocument.getPage(intent.pageNumber1);
    if (!isPdfLocationIntentCurrent(intent, rendered)) return false;
    textLayerInfo = await getPdfTextLayerInfo(
      pdfPage,
      rendered,
      intent,
    );
    if (!textLayerInfo || !isPdfLocationIntentCurrent(intent, rendered)) {
      return false;
    }
    const mapping = intent.textSource === "draft"
      ? mapPdfTextSearchHitToItemsUsingUniqueLine(
        textLayerInfo.textContent.items,
        intent.originalText,
        intent.currentText,
        intent.hit,
      )
      : mapPdfTextSearchHitToItems(
        textLayerInfo.textContent.items,
        intent.originalText,
        intent.hit,
      );
    if (mapping.status !== "mapped") {
      if (isPdfLocationIntentCurrent(intent, rendered)) {
        pdfLocationIntent = null;
        setPdfLocationState(
          mapping.status === "unsupported_line_breaks"
            ? "原页文本层包含无法安全映射的回车换行；未高亮，原输入和导出不变。"
            : mapping.status === "cross_line"
                || mapping.status === "empty_line"
              ? "命中未完整落在唯一的非空单行内；未高亮，也未猜测字框。"
              : mapping.status === "ambiguous_current_line"
                  || mapping.status === "ambiguous_original_line"
                ? "当前命中所在整行在正文或原始提取文本中出现多次；无法建立“对应原文唯一整行”，未高亮。"
                : mapping.status === "missing_original_line"
                  ? "当前命中所在整行在原始提取文本中不存在；未高亮，也未推定编辑历史。"
                  : "原页文本层与当前提取文本不能精确对应；未高亮，也未猜测字框。",
          "failed",
        );
      }
      return false;
    }
    const range = createPdfTextRangeForItems(
      textLayerInfo.textLayer.textDivs,
      mapping,
      document,
    );
    if (!range) {
      if (isPdfLocationIntentCurrent(intent, rendered)) {
        pdfLocationIntent = null;
        setPdfLocationState(
          "冻结 PDF.js 未能提供该原文区间的真实文本节点；未高亮。",
          "failed",
        );
      }
      return false;
    }
    const highlights = collectPdfTextHighlightRects(
      range,
      rendered.wrapper.getBoundingClientRect(),
    );
    range.detach?.();
    if (!isPdfLocationIntentCurrent(intent, rendered)) return false;
    if (highlights.length === 0) {
      pdfLocationIntent = null;
      setPdfLocationState(
        "该原文区间没有可验证的页内布局矩形；未高亮。",
        "failed",
      );
      return false;
    }

    const highlightLayer = Object.assign(document.createElement("div"), {
      className: "pdfProofreadHighlightLayer",
    });
    let firstHighlight = null;
    for (const rectangle of highlights) {
      const highlight = Object.assign(document.createElement("div"), {
        className: "pdfProofreadHighlightRect",
      });
      highlight.style.left = `${rectangle.left}px`;
      highlight.style.top = `${rectangle.top}px`;
      highlight.style.width = `${rectangle.width}px`;
      highlight.style.height = `${rectangle.height}px`;
      highlightLayer.append(highlight);
      firstHighlight ??= highlight;
    }
    rendered.wrapper.append(highlightLayer);
    rendered.highlightLayer = highlightLayer;
    firstHighlight?.scrollIntoView?.({
      block: "center",
      inline: "center",
    });
    setPdfLocationState(
      intent.textSource === "draft"
        ? "已按“对应原文唯一整行”在原 PDF 页高亮当前命中；位置来自冻结 PDF.js 的真实文本节点和页内矩形。"
        : "已在原 PDF 页高亮当前命中；位置来自冻结 PDF.js 的真实文本节点和页内矩形。",
      "passed",
    );
    return true;
  } catch (error) {
    if (isPdfLocationIntentCurrent(intent, rendered)) {
      pdfLocationIntent = null;
      setPdfLocationState(
        `原页定位失败：${error.message}；未高亮，校对稿和导出状态不变。`,
        "failed",
      );
    }
    return false;
  }
}

function renderTaskSlot(owner) {
  return owner === "source-preview"
    ? {
      get: () => sourcePreviewRenderTask,
      set: (value) => { sourcePreviewRenderTask = value; },
    }
    : {
      get: () => activeRenderTask,
      set: (value) => { activeRenderTask = value; },
    };
}
async function renderPdfCanvas(page, zoomPercent, owner = "active") {
  const slot = renderTaskSlot(owner);
  slot.get()?.cancel();
  slot.set(null);
  const normalizedZoom = normalizeZoomPercent(
    zoomPercent,
    DEFAULT_ZOOM_PERCENT,
  );
  const viewport = page.getViewport({
    scale: renderScaleForZoom(normalizedZoom),
  });
  const dimensions = planCanvasDimensions(
    viewport,
    window.devicePixelRatio || 1,
  );
  const canvas = document.createElement("canvas");
  canvas.width = dimensions.canvasWidth;
  canvas.height = dimensions.canvasHeight;
  canvas.style.width = `${dimensions.cssWidth}px`;
  canvas.style.height = `${dimensions.cssHeight}px`;
  const task = page.render({
    canvas,
    canvasContext: canvas.getContext("2d"),
    viewport,
    transform: dimensions.ratio === 1
      ? null
      : [dimensions.ratio, 0, 0, dimensions.ratio, 0, 0],
  });
  slot.set(task);
  try {
    await task.promise;
  } finally {
    if (slot.get() === task) slot.set(null);
  }
  return {
    canvas,
    viewport,
    dimensions,
    zoomPercent: normalizedZoom,
    fallbackFrom: null,
  };
}
async function renderPdfCanvasWithBudgetFallback(
  page,
  zoomPercent,
  owner = "active",
) {
  const requestedZoom = normalizeZoomPercent(
    zoomPercent,
    DEFAULT_ZOOM_PERCENT,
  );
  try {
    return await renderPdfCanvas(
      page,
      requestedZoom,
      owner,
    );
  } catch (error) {
    if (
      error?.code !== "render_budget_exceeded"
      || requestedZoom === DEFAULT_ZOOM_PERCENT
    ) {
      throw error;
    }
    const rendered = await renderPdfCanvas(
      page,
      DEFAULT_ZOOM_PERCENT,
      owner,
    );
    rendered.fallbackFrom = requestedZoom;
    return rendered;
  }
}
function setResult(text, state = "info") {
  $("result").textContent = text;
  $("result").dataset.state = state;
}
function setCopyState(text, state = "info") {
  $("copy-state").textContent = text;
  $("copy-state").dataset.state = state;
}
function disablePageControls(disabled) {
  $("page-select").disabled = disabled;
  $("zoom-select").disabled = disabled;
  $("modified-pages-select").disabled = disabled;
  $("modified-pages-jump").disabled = disabled;
  $("edited-text").disabled = disabled;
  $("export").disabled = disabled;
  $("search-query").disabled = disabled;
  $("search-button").disabled = disabled || !sessionId || searchInFlight;
  syncPageRestoreButtons();
}
function syncImportButton() {
  $("import-result").disabled =
    !sessionId
    || importInFlight
    || exportInFlight
    || copyInFlight
    || !currentPage
    || loadedPageNumber1 !== currentPage.pageNumber1
    || !$("result-file").files?.[0];
}

function invalidatePageRestoreUndo() {
  pageRestoreUndo = null;
  $("undo-restore-original").hidden = true;
  $("undo-restore-original").disabled = true;
}

function pageRestoreTargetIsCurrent() {
  return Boolean(
    sessionId
    && currentPage
    && loadedPageNumber1 === currentPage.pageNumber1
    && currentPage.textState === "ExtractableText"
    && !$("edited-text").disabled
    && !exportInFlight
    && !importInFlight
    && !copyInFlight
  );
}

function syncPageRestoreButtons() {
  const canRestore =
    pageRestoreTargetIsCurrent()
    && $("edited-text").value !== $("original-text").value;
  $("restore-original").disabled = !canRestore;

  if (
    pageRestoreUndo
    && (
      pageRestoreUndo.generation !== loadGeneration
      || pageRestoreUndo.sessionId !== sessionId
      || pageRestoreUndo.pageNumber1 !== loadedPageNumber1
      || pageRestoreUndo.pageNumber1 !== currentPage?.pageNumber1
      || $("edited-text").value !== pageRestoreUndo.restoredText
    )
  ) {
    invalidatePageRestoreUndo();
  }

  const canUndo = Boolean(pageRestoreUndo)
    && pageRestoreTargetIsCurrent();
  $("undo-restore-original").hidden = !pageRestoreUndo;
  $("undo-restore-original").disabled = !canUndo;
}

function restoreCurrentPageOriginal() {
  if (!pageRestoreTargetIsCurrent()) {
    syncPageRestoreButtons();
    return;
  }

  const generation = loadGeneration;
  const id = sessionId;
  const page = currentPage;
  const pageNumber1 = page.pageNumber1;
  const originalText = $("original-text").value;
  const previousText = $("edited-text").value;
  if (previousText === originalText) {
    setPageState("本页当前校对文字已与提取原文一致。", "info");
    syncPageRestoreButtons();
    return;
  }
  const accepted = typeof globalThis.confirm === "function"
    ? globalThis.confirm(
      `将物理第 ${pageNumber1} 页的校正文稿替换为提取原文；` +
      "其他物理页保持不变。继续吗？",
    )
    : false;
  if (!accepted) {
    setPageState(
      `已取消恢复物理第 ${pageNumber1} 页；当前校对文字保持不变。`,
      "info",
    );
    return;
  }
  if (
    generation !== loadGeneration
    || id !== sessionId
    || page !== currentPage
    || pageNumber1 !== loadedPageNumber1
    || originalText !== $("original-text").value
    || previousText !== $("edited-text").value
  ) {
    invalidatePageRestoreUndo();
    setPageState(
      "页面或来源已经变化；本次恢复未应用。",
      "failed",
    );
    return;
  }

  pageRestoreUndo = {
    generation,
    sessionId: id,
    pageNumber1,
    previousText,
    restoredText: originalText,
  };
  $("edited-text").value = originalText;
  saveCurrentDraft();
  invalidateSearchPresentation(
    "本页已恢复为原文；旧关键词命中已清除。",
  );
  invalidatePdfOriginalLocation(
    "本页已恢复为原文；旧原页高亮已清除。",
  );
  setPageState(
    `物理第 ${pageNumber1} 页已恢复为提取原文；可撤销本次恢复。`,
    "passed",
  );
  syncBatchExportButton();
  syncCopyButton();
  syncPageRestoreButtons();
  $("edited-text").focus();
  $("edited-text").setSelectionRange?.(
    originalText.length,
    originalText.length,
  );
}

function undoCurrentPageRestore() {
  const undo = pageRestoreUndo;
  if (
    !undo
    || !pageRestoreTargetIsCurrent()
    || undo.generation !== loadGeneration
    || undo.sessionId !== sessionId
    || undo.pageNumber1 !== loadedPageNumber1
    || undo.pageNumber1 !== currentPage?.pageNumber1
    || $("edited-text").value !== undo.restoredText
  ) {
    invalidatePageRestoreUndo();
    setPageState(
      "本次恢复已失效；没有修改当前页或其它页。",
      "failed",
    );
    return;
  }

  pageRestoreUndo = null;
  $("edited-text").value = undo.previousText;
  saveCurrentDraft();
  invalidateSearchPresentation(
    "已撤销本页原文恢复；旧关键词命中已清除。",
  );
  invalidatePdfOriginalLocation(
    "已撤销本页原文恢复；原页高亮已清除。",
  );
  setPageState(
    `已撤销物理第 ${undo.pageNumber1} 页的原文恢复。`,
    "info",
  );
  syncBatchExportButton();
  syncCopyButton();
  syncPageRestoreButtons();
  $("edited-text").focus();
  $("edited-text").setSelectionRange?.(
    undo.previousText.length,
    undo.previousText.length,
  );
}
function modifiedPagesForSession(id) {
  if (!id || pages.length === 0) return [];
  return listModifiedPages(pages, drafts.snapshot(id));
}
function invalidateModifiedPageNavigation() {
  modifiedPageNavigationGeneration += 1;
}
function modifiedPageOptions() {
  const select = $("modified-pages-select");
  return select.options ? [...select.options] : [...select.children];
}
function modifiedPageOption(pageNumber1) {
  return modifiedPageOptions()
    .find((option) => Number(option.value) === pageNumber1);
}
function createModifiedPageOption(page) {
  const option = document.createElement("option");
  option.value = String(page.pageNumber1);
  option.textContent = pageIdentityLabel(page);
  return option;
}
function syncModifiedPageControlState() {
  const hasEntries = modifiedPageOptions().length > 0;
  const disabled =
    !sessionId || !hasEntries || $("page-select").disabled;
  $("modified-pages-select").disabled = disabled;
  $("modified-pages-jump").disabled = disabled;
}
function refreshModifiedPageSummary() {
  const count = modifiedPageOptions().length;
  const state = $("modified-pages-state");
  $("modified-pages-count").textContent = `已修改页：${count} 页`;
  if (count === 0) {
    state.textContent = "没有已修改物理页；改回原文的页会自动移出。";
    state.dataset.state = "info";
    return;
  }
  state.textContent =
    `已修改 ${count} 页；选择后点“回到该页”，列表按物理页顺序。`;
  state.dataset.state = "passed";
}
function syncModifiedPageList() {
  const select = $("modified-pages-select");
  const entries = modifiedPagesForSession(sessionId);
  const priorPage = Number(select.value);
  select.replaceChildren();
  for (const page of entries) {
    select.append(createModifiedPageOption(page));
  }
  const selected = entries.find((page) => page.pageNumber1 === priorPage)
    ?? entries[0];
  if (selected) select.value = String(selected.pageNumber1);
  refreshModifiedPageSummary();
  syncModifiedPageControlState();
}
function updateModifiedPageMembership(
  pageNumber1,
  wasModified,
  isModified,
) {
  if (wasModified === isModified) return;
  const select = $("modified-pages-select");
  const existing = modifiedPageOption(pageNumber1);
  if (isModified && !existing) {
    const page = pages[pageNumber1 - 1];
    if (
      !page
      || page.pageNumber1 !== pageNumber1
      || page.textState !== "ExtractableText"
    ) return;
    const option = createModifiedPageOption(page);
    const before = modifiedPageOptions()
      .find((candidate) => Number(candidate.value) > pageNumber1);
    if (before) {
      if (typeof select.add === "function") {
        select.add(option, before);
      } else {
        select.insertBefore(option, before);
      }
    } else {
      select.append(option);
    }
    if (!$("modified-pages-select").value) {
      $("modified-pages-select").value = String(pageNumber1);
    }
  } else if (!isModified && existing) {
    const wasSelected = select.value === String(pageNumber1);
    const options = modifiedPageOptions();
    select.remove(options.indexOf(existing));
    if (wasSelected) {
      const remaining = modifiedPageOptions();
      $("modified-pages-select").value = remaining[0]?.value ?? "";
    }
    invalidateModifiedPageNavigation();
  }
  refreshModifiedPageSummary();
  syncModifiedPageControlState();
}
function setModifiedPageState(text, state = "info") {
  const target = $("modified-pages-state");
  target.textContent = text;
  target.dataset.state = state;
}
function saveCurrentDraft() {
  if (
    sessionId
    && currentPage
    && loadedPageNumber1 === currentPage.pageNumber1
    && !$("edited-text").disabled
  ) {
    const previous = drafts.get(sessionId, currentPage.pageNumber1);
    drafts.save(
      sessionId,
      currentPage.pageNumber1,
      $("edited-text").value,
      $("original-text").value,
    );
    const next = drafts.get(sessionId, currentPage.pageNumber1);
    if (previous === null && next !== null) {
      currentDraftCount += 1;
    } else if (previous !== null && next === null) {
      currentDraftCount = Math.max(0, currentDraftCount - 1);
    }
    syncDraftProtectionForPage(
      currentPage.pageNumber1,
      next,
    );
    if (previous !== next) {
      draftRevision += 1;
      updateModifiedPageMembership(
        currentPage.pageNumber1,
        previous !== null,
        next !== null,
      );
    }
  }
}
function resetDraftProtection() {
  recoverableDraftValues = new Map();
  singlePageRecoverableSnapshot = null;
  draftPagesWithoutSnapshot.clear();
  currentDraftCount = 0;
  invalidatePageRestoreUndo();
  syncBeforeUnloadGuard();
}
function markRecoverableDraftSnapshot(entries) {
  recoverableDraftValues = new Map();
  singlePageRecoverableSnapshot = null;
  draftPagesWithoutSnapshot.clear();
  for (const entry of entries) {
    if (
      Number.isInteger(entry?.pageNumber1)
      && typeof entry.text === "string"
    ) {
      recoverableDraftValues.set(entry.pageNumber1, entry.text);
    }
  }
  if (!sessionId) return;
  const draftsNow = new Map(
    drafts.snapshot(sessionId).map(
      (draft) => [draft.pageNumber1, draft.text],
    ),
  );
  const pages = new Set([
    ...recoverableDraftValues.keys(),
    ...draftsNow.keys(),
  ]);
  for (const pageNumber1 of pages) {
    syncDraftProtectionForPage(
      pageNumber1,
      draftsNow.get(pageNumber1) ?? null,
      false,
    );
  }
  syncBeforeUnloadGuard();
}
function markRecoverableDraftPage(
  pageNumber1,
  text,
  originalText,
) {
  if (!Number.isInteger(pageNumber1)) return;
  singlePageRecoverableSnapshot = text === originalText
    ? null
    : {pageNumber1, text};
  syncBeforeUnloadGuard();
}
function syncDraftProtectionForPage(
  pageNumber1,
  text,
  synchronizeGuard = true,
) {
  const current = typeof text === "string" ? text : null;
  const recoverable = recoverableDraftValues.has(pageNumber1)
    ? recoverableDraftValues.get(pageNumber1)
    : null;
  if (current === recoverable) {
    draftPagesWithoutSnapshot.delete(pageNumber1);
  } else {
    draftPagesWithoutSnapshot.add(pageNumber1);
  }
  if (synchronizeGuard)
    syncBeforeUnloadGuard();
}
function draftCountWithoutSnapshot() {
  if (currentDraftCount === 0) return 0;
  if (draftPagesWithoutSnapshot.size === 0) return 0;
  if (
    currentDraftCount === 1
    && singlePageRecoverableSnapshot
  ) {
    const pageNumber1 = singlePageRecoverableSnapshot.pageNumber1;
    if (
      drafts.get(sessionId, pageNumber1)
      === singlePageRecoverableSnapshot.text
    ) {
      return 0;
    }
  }
  return currentDraftCount;
}
function handleProofreadBeforeUnload(event) {
  saveCurrentDraft();
  if (draftCountWithoutSnapshot() === 0) return;
  event.preventDefault();
  event.returnValue = "";
}
function syncBeforeUnloadGuard() {
  const needed =
    !shutdownAccepted && draftCountWithoutSnapshot() > 0;
  if (needed === beforeUnloadGuardAttached) return;
  if (needed) {
    addEventListener(
      "beforeunload",
      handleProofreadBeforeUnload,
    );
    beforeUnloadGuardAttached = true;
  } else {
    removeEventListener(
      "beforeunload",
      handleProofreadBeforeUnload,
    );
    beforeUnloadGuardAttached = false;
  }
}
function setSearchState(text, state = "info") {
  $("search-state").textContent = text;
  $("search-state").dataset.state = state;
}
function syncSearchButton() {
  $("search-button").disabled =
    !sessionId || searchInFlight || $("search-query").disabled;
}
function syncCopyButton() {
  $("copy-all").disabled =
    !sessionId
    || importInFlight
    || exportInFlight
    || copyInFlight
    || corpusPreparationInFlight;
  syncPageRestoreButtons();
}
function invalidateSearchPresentation(message) {
  searchRequestGeneration += 1;
  searchInFlight = false;
  $("search-results").replaceChildren();
  invalidatePdfOriginalLocation();
  setSearchState(message);
  syncSearchButton();
}
function invalidateSearchForSource(message) {
  searchCorpusSessionId = null;
  searchCorpusPages = null;
  proofreadCorpusRequest = null;
  invalidateSearchPresentation(message);
}
function syncBatchExportButton() {
  $("export-all").disabled =
    !sessionId || exportInFlight || importInFlight || copyInFlight;
  syncPageRestoreButtons();
}
function beginExclusiveExport() {
  if (exportInFlight || copyInFlight) return false;
  exportInFlight = true;
  $("export").disabled = true;
  $("export-all").disabled = true;
  $("result-file").disabled = true;
  syncImportButton();
  syncCopyButton();
  return true;
}
function finishExclusiveExport(generation, id) {
  if (generation !== loadGeneration || id !== sessionId) return;
  exportInFlight = false;
  $("result-file").disabled = false;
  syncBatchExportButton();
  syncImportButton();
  syncCopyButton();
  if (
    currentPage
    && loadedPageNumber1 === currentPage.pageNumber1
    && !$("edited-text").disabled
  ) {
    $("export").disabled = false;
  }
}
function beginExclusiveImport() {
  if (importInFlight || exportInFlight || copyInFlight) return false;
  invalidateModifiedPageNavigation();
  importInFlight = true;
  disablePageControls(true);
  $("export-all").disabled = true;
  $("result-file").disabled = true;
  syncImportButton();
  syncCopyButton();
  return true;
}
function finishExclusiveImport(generation, id) {
  if (generation !== loadGeneration || id !== sessionId) return;
  invalidateModifiedPageNavigation();
  importInFlight = false;
  $("result-file").disabled = false;
  $("page-select").disabled = false;
  $("search-query").disabled = false;
  if (
    currentPage
    && loadedPageNumber1 === currentPage.pageNumber1
    && currentPage.textState === "ExtractableText"
  ) {
    $("edited-text").disabled = false;
    $("export").disabled = false;
  }
  syncModifiedPageList();
  syncSearchButton();
  syncBatchExportButton();
  syncImportButton();
  syncCopyButton();
}
function updatePageMeta(page) {
  const label = page.pageLabel == null ? "无页标签" : `页标签 ${JSON.stringify(page.pageLabel)}`;
  const duplicate = page.labelOccurrences > 1
    ? `（共 ${page.labelOccurrences} 页重复，物理页为准）`
    : "";
  $("page-meta").textContent =
    `物理第 ${page.pageNumber1} 页 · ${label}${duplicate} · ${page.textState}`;
}
async function loadProofreadCorpus(id, generation) {
  if (searchCorpusSessionId === id && searchCorpusPages !== null) {
    return searchCorpusPages;
  }
  if (proofreadCorpusRequest?.sessionId === id) {
    return await proofreadCorpusRequest.promise;
  }
  const request = (async () => {
    const response = await fetch(`/api/sessions/${id}/proofread-pages`);
    const corpus = await response.json();
    if (!response.ok) {
      throw new Error(corpus.message ?? corpus.code ?? "读取校正文稿失败");
    }
    if (generation !== loadGeneration || id !== sessionId) return null;
    if (
      corpus.sessionId !== id
      || corpus.pdfSha256 !== loadedPdfSha256
      || corpus.extractionSha256 !== loadedExtractionSha256
    ) {
      throw new Error("读取期间来源身份发生变化。");
    }
    searchCorpusSessionId = id;
    searchCorpusPages = corpus.pages;
    setCopyState(
      "整份复制语料已准备；按钮只写入剪贴板。",
      "passed",
    );
    syncCopyButton();
    return searchCorpusPages;
  })();
  proofreadCorpusRequest = {sessionId: id, promise: request};
  try {
    return await request;
  } finally {
    if (proofreadCorpusRequest?.promise === request) {
      proofreadCorpusRequest = null;
    }
  }
}
async function prepareProofreadCorpus(id, generation) {
  if (
    !id
    || generation !== loadGeneration
    || id !== sessionId
    || corpusPreparationInFlight
  ) return;
  corpusPreparationInFlight = true;
  setCopyState("正在准备整份复制语料…", "info");
  syncCopyButton();
  try {
    const corpusPages = await loadProofreadCorpus(id, generation);
    if (
      corpusPages === null
      || generation !== loadGeneration
      || id !== sessionId
    ) return;
    setCopyState(
      "整份复制语料已准备；按钮只写入剪贴板。",
      "passed",
    );
  } catch (error) {
    if (generation === loadGeneration && id === sessionId) {
      setCopyState(
        `整份复制语料准备失败：${error.message}。再次点击“复制整份已校对文本”可重试；本次未写剪贴板。`,
        "failed",
      );
    }
  } finally {
    if (generation === loadGeneration && id === sessionId) {
      corpusPreparationInFlight = false;
      syncCopyButton();
    }
  }
}
async function jsonRequest(url, options = {}) {
  const response = await fetch(url, options);
  const text = await response.text();
  let value;
  try { value = JSON.parse(text); } catch { value = { message: text }; }
  if (!response.ok) {
    const error = new Error(value.message ?? "本地请求失败");
    error.code = value.code ?? "local_request_failed";
    throw error;
  }
  return value;
}
async function uploadRaw(url, bytes, contentType) {
  const response = await fetch(url, {
    method: "PUT",
    headers: { "Content-Type": contentType },
    body: bytes,
  });
  const value = await response.json();
  if (!response.ok) throw new Error(value.message ?? value.code ?? "上传失败");
  return value;
}
async function importPriorResult(file, id, generation) {
  if (!file || !id || generation !== loadGeneration || id !== sessionId) {
    return {status: "stale"};
  }
  const sourceIntentAtStart = sourceIntentGeneration;
  saveCurrentDraft();
  const existing = drafts.snapshot(id);
  if (existing.length > 0) {
    const accepted = typeof globalThis.confirm === "function"
      ? globalThis.confirm(
        `当前会话有 ${existing.length} 页校对内容；` +
        "导入旧校对稿将更新这些页。继续吗？",
      )
      : false;
    if (!accepted) {
      setStatus("已取消导入旧校对稿；当前草稿保持不变。", "info");
      return {status: "cancelled"};
    }
  }
  if (!beginExclusiveImport()) return {status: "busy"};
  const revisionAtStart = draftRevision;
  let draftApplied = false;
  setResult("");
  setStatus(
    "正在核对旧校对结果的 PDF、提取文件、完整物理页和修订记录…",
  );
  try {
    const bytes = await file.arrayBuffer();
    const value = await jsonRequest(`/api/sessions/${id}/import-result`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: bytes,
    });
    if (
      generation !== loadGeneration
      || id !== sessionId
      || sourceIntentAtStart !== sourceIntentGeneration
      || revisionAtStart !== draftRevision
      || !Array.isArray(value.importedDrafts)
    ) {
      return {status: "stale"};
    }
    drafts.replaceSession(id, value.importedDrafts);
    currentDraftCount = value.importedDrafts.length;
    invalidatePageRestoreUndo();
    markRecoverableDraftSnapshot(value.importedDrafts);
    draftApplied = true;
    draftRevision += 1;
    invalidateModifiedPageNavigation();
    syncModifiedPageList();
    invalidateSearchPresentation(
      "旧校对稿已导入当前会话；输入关键词可查找恢复后的校正文稿。",
    );
    let refreshError = null;
    if (currentPage && pdfDocument) {
      try {
        const refreshed = await selectPageFor(
          pdfDocument,
          id,
          pages,
          currentPage.pageNumber1,
          generation,
        );
        if (!refreshed) refreshError = new Error("当前物理页未能完成刷新。");
      } catch (error) {
        refreshError = error;
      }
    }
    if (generation !== loadGeneration || id !== sessionId) {
      return {status: "stale"};
    }
    const imported = value.importedDrafts.length;
    const appliedPageCount = value.appliedPageNumbers?.length ?? imported;
    const noOp = value.noOpPageNumbers?.length ?? 0;
    setStatus(
      imported > 0
        ? `旧校对稿已核对并恢复 ${imported} 个实际修改页；可继续编辑或另存。`
        : "旧校对稿已核对，但没有需要恢复的实际修改页。",
      "passed",
    );
    setResult(
      `旧结果含 ${appliedPageCount} 个修订记录；${noOp} 个与提取原文相同的记录未生成草稿。` +
      "未提供原 corrections 文件，因此本入口不宣称已核验其历史 SHA。",
      "info",
    );
    if (refreshError) {
      setStatus(
        `旧校对稿已导入并保留草稿，但当前物理页显示刷新失败：${refreshError.message}。可切换物理页后返回重试。`,
        "failed",
      );
      return {status: "imported-refresh-failed", value, error: refreshError};
    }
    return {status: "imported", value};
  } catch (error) {
    if (
      generation === loadGeneration
      && id === sessionId
      && sourceIntentAtStart === sourceIntentGeneration
    ) {
      setStatus(
        draftApplied
          ? `旧校对稿已导入并保留草稿，但后续处理失败：${error.message}。`
          : `旧校对稿未导入：${error.message}；当前草稿保持不变。`,
        "failed",
      );
    }
    return {
      status: draftApplied ? "imported-followup-failed" : "failed",
      error,
    };
  } finally {
    finishExclusiveImport(generation, id);
  }
}
async function openPdfFor(id) {
  return await pdfjs.getDocument({
    url: `/api/sessions/${id}/pdf`,
    cMapUrl: "/vendor/pdfjs/cmaps/",
    cMapPacked: true,
    standardFontDataUrl: "/vendor/pdfjs/standard_fonts/",
    wasmUrl: "/vendor/pdfjs/wasm/",
    iccUrl: "/vendor/pdfjs/iccs/",
    isEvalSupported: false,
    enableXfa: false,
    useSystemFonts: true,
    disableAutoFetch: true,
    disableStream: true,
  }).promise;
}
async function renderPageFor(documentHandle, id, pageNumber1, request, generation) {
  const page = await documentHandle.getPage(pageNumber1);
  if (generation !== loadGeneration || !gate.accepts(request, id, pageNumber1)) return false;
  const rendered = await renderPdfCanvasWithBudgetFallback(
    page,
    selectedZoomPercent(),
    "active",
  );
  if (
    generation !== loadGeneration
    || !gate.accepts(request, id, pageNumber1)
  ) return false;
  publishViewportCanvas(rendered, id, pageNumber1);
  if (rendered.fallbackFrom !== null) {
    setZoomState(
      `${rendered.fallbackFrom}% 超过本页预览预算；已回落到 ${rendered.zoomPercent}%。`,
      "passed",
    );
  }
  return true;
}
async function prepareFirstPageFor(
  documentHandle,
  id,
  page,
  requestGeneration,
) {
  if (!page) throw new Error("所选来源没有可显示的首个物理页。");
  const rendered = await documentHandle.getPage(page.pageNumber1);
  if (requestGeneration !== sourceIntentGeneration) return null;
  const raster = await renderPdfCanvasWithBudgetFallback(
    rendered,
    selectedZoomPercent(),
    "source-preview",
  );
  if (requestGeneration !== sourceIntentGeneration) return null;
  const response = await fetch(
    `/api/sessions/${id}/page/${page.pageNumber1}`,
  );
  const text = await response.json();
  if (!response.ok) {
    throw new Error(text.message ?? text.code ?? "读取首个物理页失败");
  }
  if (requestGeneration !== sourceIntentGeneration) return null;
  return {
    rendered: raster,
    page,
    text,
  };
}
function publishPreparedPage(
  prepared,
  id,
  pageList,
  generation,
) {
  const page = pageList[prepared.page.pageNumber1 - 1];
  if (
    !page
    || generation !== loadGeneration
    || id !== sessionId
  ) return false;
  const pageNumber1 = page.pageNumber1;
  const request = gate.begin(id, pageNumber1);
  if (!gate.accepts(request, id, pageNumber1)) return false;

  invalidatePageRestoreUndo();
  currentPage = page;
  loadedPageNumber1 = pageNumber1;
  publishViewportCanvas(
    prepared.rendered,
    id,
    pageNumber1,
  );
  if (prepared.rendered.fallbackFrom !== null) {
    setZoomState(
      `${prepared.rendered.fallbackFrom}% 超过本页预览预算；已回落到 ${prepared.rendered.zoomPercent}%。`,
      "passed",
    );
  }
  updatePageMeta(page);
  $("page-select").value = String(pageNumber1);
  $("original-text").value = prepared.text.text ?? "";
  const draft = drafts.get(id, pageNumber1);
  $("edited-text").value = prepared.text.textState === "ExtractableText"
    ? (draft ?? prepared.text.text ?? "")
    : "";
  if (prepared.text.textState !== "ExtractableText") {
    $("edited-text").disabled = true;
    $("export").disabled = true;
    setPageState("本物理页无可提取文本层；不会启动 OCR。", "failed");
    setPdfLocationState(
      "本页没有可映射的 PDF 文本层，不能在原页高亮文字。",
      "failed",
    );
  } else {
    $("edited-text").disabled = false;
    $("export").disabled = exportInFlight || copyInFlight;
    setPageState(
      `${draft === null ? "" : "已恢复本页草稿。"}物理第 ${pageNumber1} 页已就绪；页标签重复时以物理页号为准。`,
      "passed",
    );
    setPdfLocationState(
      "未修改页沿用全页精确映射；修改页仅在命中完整落在“对应原文唯一整行”时可高亮。",
      "info",
    );
  }
  $("page-select").disabled = false;
  $("zoom-select").disabled = false;
  $("search-query").disabled = false;
  syncSearchButton();
  syncImportButton();
  syncBatchExportButton();
  syncCopyButton();
  syncPageRestoreButtons();
  return true;
}
async function selectPageFor(documentHandle, id, pageList, pageNumber1, generation) {
  const page = pageList[pageNumber1 - 1];
  if (!page || generation !== loadGeneration) return false;
  invalidatePageRestoreUndo();
  zoomRequestGeneration += 1;
  const request = gate.begin(id, pageNumber1);
  currentPage = page;
  loadedPageNumber1 = null;
  syncImportButton();
  updatePageMeta(page);
  $("page-select").value = String(pageNumber1);
  disablePageControls(true);
  $("original-text").value = "";
  $("edited-text").value = "";
  showViewportMessage(`正在渲染物理第 ${pageNumber1} 页…`);
  setResult("");
  try {
    if (!await renderPageFor(documentHandle, id, pageNumber1, request, generation)) return false;
    const response = await fetch(`/api/sessions/${id}/page/${pageNumber1}`);
    const text = await response.json();
    if (!response.ok) throw new Error(text.message ?? text.code ?? "读取提取文本失败");
    if (generation !== loadGeneration || !gate.accepts(request, id, pageNumber1)) return false;
    loadedPageNumber1 = pageNumber1;
    $("original-text").value = text.text ?? "";
    const draft = drafts.get(id, pageNumber1);
    $("edited-text").value = text.textState === "ExtractableText"
      ? (draft ?? text.text ?? "")
      : "";
    if (text.textState !== "ExtractableText") {
      $("edited-text").disabled = true;
      $("export").disabled = true;
      setPageState("本物理页无可提取文本层；不会启动 OCR。", "failed");
    } else {
      $("edited-text").disabled = false;
      $("export").disabled = exportInFlight || copyInFlight;
    }
    setPageState(
      text.textState === "ExtractableText"
        ? `${draft === null ? "" : "已恢复本页草稿。"}物理第 ${pageNumber1} 页已就绪；页标签重复时以物理页号为准。`
        : `物理第 ${pageNumber1} 页无可提取文本层；不会启动 OCR。`,
      text.textState === "ExtractableText" ? "passed" : "failed",
    );
    setPdfLocationState(
      text.textState === "ExtractableText"
        ? "未修改页沿用全页精确映射；修改页仅在命中完整落在“对应原文唯一整行”时可高亮。"
        : "本页没有可映射的 PDF 文本层，不能在原页高亮文字。",
      text.textState === "ExtractableText" ? "info" : "failed",
    );
    return true;
  } catch (error) {
    if (
      generation === loadGeneration
      && id === sessionId
      && currentPage?.pageNumber1 === pageNumber1
    ) {
      if (error?.code === "render_budget_exceeded") {
        $("zoom-select").value = String(DEFAULT_ZOOM_PERCENT);
        setZoomState(
          `物理第 ${pageNumber1} 页在 100% 仍超过本地预览预算；请选择其他物理页，原页草稿未丢失。`,
          "failed",
        );
      }
    }
    throw error;
  } finally {
    if (
      generation === loadGeneration
      && id === sessionId
      && currentPage?.pageNumber1 === pageNumber1
    ) {
      $("page-select").disabled = false;
      syncModifiedPageControlState();
      $("zoom-select").disabled =
        loadedPageNumber1 !== pageNumber1;
      $("search-query").disabled = false;
      syncSearchButton();
      syncImportButton();
      syncPageRestoreButtons();
    }
  }
}

async function rerenderCurrentPageAtZoom() {
  const generation = loadGeneration;
  const id = sessionId;
  const documentHandle = pdfDocument;
  const page = currentPage;
  const pageNumber1 = page?.pageNumber1;
  const requestedZoom = selectedZoomPercent();
  if (
    !id
    || !documentHandle
    || !page
    || loadedPageNumber1 !== pageNumber1
  ) {
    $("zoom-select").value = String(committedZoomPercent);
    return;
  }
  const zoomIntent = ++zoomRequestGeneration;
  const selectionStart = $("edited-text").selectionStart;
  const selectionEnd = $("edited-text").selectionEnd;
  $("zoom-select").disabled = true;
  setZoomState(
    `正在以 ${requestedZoom}% 重绘原页；当前文字、草稿和来源保持不变。`,
    "info",
  );
  try {
    const pdfPage = await documentHandle.getPage(pageNumber1);
    if (
      generation !== loadGeneration
      || id !== sessionId
      || documentHandle !== pdfDocument
      || page !== currentPage
      || pageNumber1 !== loadedPageNumber1
      || zoomIntent !== zoomRequestGeneration
    ) return;
    const rendered = await renderPdfCanvas(
      pdfPage,
      requestedZoom,
      "active",
    );
    if (
      generation !== loadGeneration
      || id !== sessionId
      || documentHandle !== pdfDocument
      || page !== currentPage
      || pageNumber1 !== loadedPageNumber1
      || zoomIntent !== zoomRequestGeneration
    ) return;
    publishViewportCanvas(rendered, id, pageNumber1);
    const locationIntent = pdfLocationIntent;
    if (locationIntent) {
      await renderPdfOriginalLocation(locationIntent);
    }
    $("edited-text").selectionStart = selectionStart;
    $("edited-text").selectionEnd = selectionEnd;
  } catch (error) {
    if (
      generation === loadGeneration
      && id === sessionId
      && documentHandle === pdfDocument
      && page === currentPage
      && pageNumber1 === loadedPageNumber1
      && zoomIntent === zoomRequestGeneration
    ) {
      $("zoom-select").value = String(committedZoomPercent);
      setZoomState(
        error?.code === "render_budget_exceeded"
          ? `${requestedZoom}% 原页超过本地预览预算；未应用，继续显示 ${committedZoomPercent}%。`
          : `${requestedZoom}% 原页重绘失败；未应用，继续显示 ${committedZoomPercent}%。`,
        "failed",
      );
    }
  } finally {
    if (
      generation === loadGeneration
      && id === sessionId
      && documentHandle === pdfDocument
      && page === currentPage
      && pageNumber1 === loadedPageNumber1
      && zoomIntent === zoomRequestGeneration
    ) {
      $("zoom-select").disabled = false;
    }
  }
}

$("load").onclick = async () => {
  const {pdf: pdfFile, extraction: extractionFile} = pendingFiles();
  if (!pdfFile) {
    setStatus(
      sessionId
        ? "待选来源没有 PDF；当前校对会话和草稿保持不变。"
        : "请选择 PDF。提取文本 JSON 可选；不选择时会从本次 PDF 副本显式提取文本。",
      sessionId ? "info" : "failed",
    );
    updateSourceState(sessionId ? "info" : "failed");
    return;
  }
  if (sessionId && selectionMatchesCurrent()) {
    setStatus(
      "当前来源已经载入；所有草稿保持不变。要继续旧稿请使用“导入旧校对稿”。",
      "info",
    );
    updateSourceState("passed");
    return;
  }

  saveCurrentDraft();
  const activeSessionAtStart = sessionId;
  const activeDraftCount = activeSessionAtStart
    ? drafts.snapshot(activeSessionAtStart).length
    : 0;
  if (activeSessionAtStart && activeDraftCount > 0) {
    const accepted = typeof globalThis.confirm === "function"
      ? globalThis.confirm(
        `当前会话有 ${activeDraftCount} 页校对内容；载入待选来源将关闭当前会话。` +
        "已单独导出的结果不会由本入口自动恢复。继续吗？",
      )
      : false;
    if (!accepted) {
      setStatus(
        `已取消载入待选来源；当前校对会话和 ${activeDraftCount} 页校对内容保持不变。`,
        "info",
      );
      updateSourceState();
      return;
    }
  }

  const requestGeneration = ++sourceIntentGeneration;
  sourceLoadPendingGeneration = requestGeneration;
  const revisionAtStart = draftRevision;
  updateSourceState();
  setStatus(
    activeSessionAtStart
      ? "正在核验待载入来源；当前校对会话、导出、复制和草稿仍保持可用。"
      : "正在创建本地会话并核验待载入来源…",
    "info",
  );

  let localDocument = null;
  let localSessionId = null;
  let localMetadata = null;
  let localPages = [];
  let preparedPage = null;
  let sourceStateAtEnd = "info";
  try {
    const created = await jsonRequest("/api/sessions", { method: "POST" });
    if (requestGeneration !== sourceIntentGeneration) return;
    localSessionId = created.sessionId;
    await uploadRaw(
      `/api/sessions/${localSessionId}/pdf`,
      await pdfFile.arrayBuffer(),
      "application/pdf",
    );
    if (requestGeneration !== sourceIntentGeneration) return;
    if (extractionFile) {
      await uploadRaw(
        `/api/sessions/${localSessionId}/extraction`,
        await extractionFile.arrayBuffer(),
        "application/json",
      );
      if (requestGeneration !== sourceIntentGeneration) return;
      localMetadata = await jsonRequest(
        `/api/sessions/${localSessionId}/pages`,
      );
    } else {
      if (requestGeneration === sourceIntentGeneration) {
        setStatus(
          activeSessionAtStart
            ? "正在核验待载入 PDF 的文本层；当前校对会话保持可用。"
            : "正在从 PDF 会话副本提取文本层；不会启动 OCR。",
          "info",
        );
      }
      localMetadata = await jsonRequest(
        `/api/sessions/${localSessionId}/extract-text`,
        { method: "POST" },
      );
    }
    if (requestGeneration !== sourceIntentGeneration) return;
    if (
      localMetadata.sessionId !== localSessionId
      || typeof localMetadata.pdfSha256 !== "string"
      || typeof localMetadata.extractionSha256 !== "string"
    ) {
      throw new Error("来源身份响应不完整。");
    }
    if (
      activeSessionAtStart
      && activeSessionAtStart === sessionId
      && localMetadata.pdfSha256 === loadedPdfSha256
      && localMetadata.extractionSha256 === loadedExtractionSha256
    ) {
      currentPdfFile = pdfFile;
      currentExtractionFile = extractionFile;
      currentExtractionGenerated =
        localMetadata.extractionGenerated === true;
      setStatus(
        "待载入来源的 PDF 与提取文本身份和当前会话一致；保留当前校对与全部草稿。",
        "passed",
      );
      sourceStateAtEnd = "passed";
      updateSourceState("passed");
      return;
    }
    localPages = localMetadata.pages;
    localDocument = await openPdfFor(localSessionId);
    if (
      requestGeneration !== sourceIntentGeneration
      || activeSessionAtStart !== sessionId
    ) {
      return;
    }
    preparedPage = await prepareFirstPageFor(
      localDocument,
      localSessionId,
      localPages[0],
      requestGeneration,
    );
    if (!preparedPage) return;
    if (
      requestGeneration !== sourceIntentGeneration
      || activeSessionAtStart !== sessionId
    ) {
      return;
    }
    if (revisionAtStart !== draftRevision) {
      setStatus(
        "待载入来源已核验，但等待期间当前草稿发生变化；未切换来源。" +
        "当前校对会话和草稿保持不变，请确认后再次点击载入。",
        "info",
      );
      updateSourceState();
      return;
    }
    if (exportInFlight || importInFlight || copyInFlight) {
      setStatus(
        "待载入来源已核验，但当前导出、复制或旧稿导入仍在进行；未切换来源。" +
        "操作完成后请再次点击载入。",
        "info",
      );
      updateSourceState();
      return;
    }

    const previousSessionId = sessionId;
    const previousDocument = pdfDocument;
    loadGeneration += 1;
    zoomRequestGeneration += 1;
    invalidateModifiedPageNavigation();
    const generation = loadGeneration;
    gate.clear();
    activeRenderTask?.cancel();
    activeRenderTask = null;
    sourcePreviewRenderTask?.cancel();
    sourcePreviewRenderTask = null;
    if (previousSessionId) drafts.clearSession(previousSessionId);
    exportInFlight = false;
    importInFlight = false;
    copyInFlight = false;
    corpusPreparationInFlight = false;
    draftRevision += 1;
    resetDraftProtection();

    sessionId = localSessionId;
    pdfDocument = localDocument;
    localDocument = null;
    pages = localPages;
    loadedPdfSha256 = localMetadata.pdfSha256;
    loadedExtractionSha256 = localMetadata.extractionSha256;
    currentPdfFile = pdfFile;
    currentExtractionFile = extractionFile;
    currentExtractionGenerated =
      localMetadata.extractionGenerated === true;
    if (previousDocument && previousDocument !== pdfDocument) {
      previousDocument.destroy().catch(() => {});
    }

    currentPage = null;
    loadedPageNumber1 = null;
    $("result-file").disabled = false;
    $("page-select").replaceChildren();
    $("page-select").disabled = true;
    $("original-text").value = "";
    $("edited-text").value = "";
    $("search-query").value = "";
    $("page-meta").textContent = "";
    showViewportMessage("正在载入新来源。");
    setResult("");
    setCopyState("正在载入来源并准备整份复制语料…", "info");
    disablePageControls(true);
    invalidateSearchForSource(
      "正在载入来源；载入完成后可跨物理页查找。",
    );
    syncBatchExportButton();
    syncImportButton();
    for (const page of pages) {
      const option = document.createElement("option");
      option.value = String(page.pageNumber1);
      option.textContent =
        `物理第 ${page.pageNumber1} 页 · ` +
        `${page.pageLabel == null ? "无页标签" : `页标签 ${page.pageLabel}`} · ${page.textState}`;
      $("page-select").append(option);
    }
    syncModifiedPageList();
    $("page-select").disabled = false;
    syncModifiedPageControlState();
    $("search-query").disabled = false;
    syncSearchButton();
    invalidateSearchPresentation(
      "来源已载入；输入关键词后查找当前校正文稿。",
    );
    syncBatchExportButton();
    syncImportButton();
    syncCopyButton();
    sourceStateAtEnd = "passed";
    void prepareProofreadCorpus(sessionId, generation);
    if (
      !publishPreparedPage(
        preparedPage,
        sessionId,
        pages,
        generation,
      )
    ) {
      setStatus(
        "新来源首个物理页无法发布；请重新载入。",
        "failed",
      );
      sourceStateAtEnd = "failed";
      return;
    }
    if (generation !== loadGeneration || sessionId !== localSessionId) return;
    if (localMetadata.extractionGenerated) {
      const textPages = Number(
        localMetadata.summary?.extractableTextPages ?? 0,
      );
      const noTextPages = Number(
        localMetadata.summary?.noExtractableTextPages ?? 0,
      );
      setStatus(
        noTextPages === localMetadata.pages.length
          ? "来源身份已核验。该 PDF 没有可提取文本层；不会启动 OCR。"
          : `来源身份已核验；已从 PDF 副本提取 ${textPages} 个可文本页。`,
        "passed",
      );
      const link = document.createElement("a");
      link.href =
        `/api/sessions/${localMetadata.sessionId}/extraction`;
      link.download = "extraction.json";
      link.textContent = "下载本次提取文本 JSON";
      link.className = "download";
      $("result").replaceChildren(
        document.createTextNode(
          "本次提取文本已保存为会话文件；原 PDF 未修改。",
        ),
        document.createElement("br"),
        link,
        document.createElement("br"),
        document.createTextNode(
          `本地提取文件：${localMetadata.generatedExtractionPath}`,
        ),
      );
      $("result").dataset.state = "passed";
    } else {
      setStatus(
        "来源身份已核验。选择物理页后校对右侧文本。",
        "passed",
      );
    }
  } catch (error) {
    if (requestGeneration !== sourceIntentGeneration) return;
    if (activeSessionAtStart !== sessionId) return;
    if (activeSessionAtStart) {
      const currentDraftCount =
        drafts.snapshot(activeSessionAtStart).length;
      setStatus(
        `待载入来源无法核验：${error.message}。当前校对会话和 ` +
        `${currentDraftCount} 页校对内容保持不变；仍可继续编辑、导出或复制旧稿。`,
        "failed",
      );
    } else {
      setStatus(`无法载入：${error.message}`, "failed");
      disablePageControls(true);
      syncBatchExportButton();
      syncImportButton();
      syncCopyButton();
      setCopyState("来源载入失败；整份复制语料不可用。", "failed");
    }
    sourceStateAtEnd = "failed";
  } finally {
    if (localDocument && localDocument !== pdfDocument) {
      localDocument.destroy().catch(() => {});
    }
    if (requestGeneration === sourceIntentGeneration) {
      sourceLoadPendingGeneration = null;
      updateSourceState(sourceStateAtEnd);
    }
  }
};
$("modified-pages-jump").onclick = async () => {
  const pageNumber1 = Number($("modified-pages-select").value);
  saveCurrentDraft();
  const generation = loadGeneration;
  const id = sessionId;
  const documentHandle = pdfDocument;
  const navigationIntent = ++modifiedPageNavigationGeneration;
  if (
    !id
    || !documentHandle
    || !Number.isInteger(pageNumber1)
    || !modifiedPagesForSession(id)
      .some((page) => page.pageNumber1 === pageNumber1)
  ) {
    syncModifiedPageList();
    setModifiedPageState(
      "该已修改页已失效；列表已更新，请重新选择。",
      "failed",
    );
    return;
  }
  if (
    loadedPageNumber1 === pageNumber1
    && currentPage?.pageNumber1 === pageNumber1
  ) {
    setModifiedPageState(
      `当前已在物理第 ${pageNumber1} 页；校正文稿和缩放状态保持不变。`,
      "passed",
    );
    return;
  }
  try {
    const opened = await selectPageFor(
      documentHandle,
      id,
      pages,
      pageNumber1,
      generation,
    );
    if (
      navigationIntent !== modifiedPageNavigationGeneration
      || generation !== loadGeneration
      || id !== sessionId
    ) return;
    if (
      !opened
      || loadedPageNumber1 !== pageNumber1
      || currentPage?.pageNumber1 !== pageNumber1
    ) {
      setModifiedPageState(
        `未能返回物理第 ${pageNumber1} 页；当前草稿未丢失。`,
        "failed",
      );
      return;
    }
    setModifiedPageState(
      `已返回物理第 ${pageNumber1} 页；当前校正文稿和缩放状态已保留。`,
      "passed",
    );
  } catch (error) {
    if (
      navigationIntent === modifiedPageNavigationGeneration
      && generation === loadGeneration
      && id === sessionId
    ) {
      setModifiedPageState(
        `返回物理第 ${pageNumber1} 页失败：${error.message}；当前草稿未丢失。`,
        "failed",
      );
    }
  }
};
$("page-select").onchange = async () => {
  invalidateModifiedPageNavigation();
  saveCurrentDraft();
  const generation = loadGeneration;
  const id = sessionId;
  const documentHandle = pdfDocument;
  const pageNumber1 = Number($("page-select").value);
  if (!id || !documentHandle) return;
  loadedPageNumber1 = null;
  $("edited-text").value = "";
  $("original-text").value = "";
  disablePageControls(true);
  syncImportButton();
  setResult("");
  try {
    await selectPageFor(documentHandle, id, pages, pageNumber1, generation);
  } catch (error) {
    if (
      generation === loadGeneration
      && id === sessionId
      && currentPage?.pageNumber1 === pageNumber1
    ) {
      setPageState(`读取失败：${error.message}`, "failed");
    }
  }
};
$("zoom-select").onchange = rerenderCurrentPageAtZoom;
function pageIdentityLabel(hit) {
  const label = hit.pageLabel == null
    ? "无页标签"
    : `页标签 ${JSON.stringify(hit.pageLabel)}`;
  const duplicate = hit.labelOccurrences > 1
    ? "；重复标签，按物理页"
    : "";
  return `物理第 ${hit.pageNumber1} 页 · ${label}${duplicate}`;
}

function selectLoadedSearchHit(id, hit) {
  if (
    !id
    || id !== sessionId
    || currentPage?.pageNumber1 !== hit.pageNumber1
    || loadedPageNumber1 !== hit.pageNumber1
  ) {
    return false;
  }
  const currentDraft = drafts.get(id, hit.pageNumber1);
  if (
    (hit.textSource === "draft" && currentDraft === null)
    || (hit.textSource === "extracted" && currentDraft !== null)
    || !["draft", "extracted"].includes(hit.textSource)
  ) {
    return false;
  }
  const control = $("edited-text");
  if (control.disabled) return false;
  const selection = resolveProofreadSearchHitSelection(
    control.value,
    hit,
  );
  if (selection === null || selection.text !== control.value) return false;
  if (typeof control.setSelectionRange !== "function") return false;
  control.focus();
  control.setSelectionRange(selection.startIndex, selection.endIndex, "forward");
  return true;
}

async function locateLoadedSearchHitInOriginalPage(
  hit,
  presentationGeneration,
  presentationDraftRevision,
  query,
) {
  const generation = loadGeneration;
  const id = sessionId;
  const documentHandle = pdfDocument;
  if (
    presentationGeneration !== searchRequestGeneration
    || presentationDraftRevision !== draftRevision
    || generation !== loadGeneration
    || !id
    || id !== sessionId
    || !documentHandle
    || ($("search-query").value ?? "").trim() !== query
  ) {
    return false;
  }
  try {
    invalidateModifiedPageNavigation();
    if (
      currentPage?.pageNumber1 !== hit.pageNumber1
      || loadedPageNumber1 !== hit.pageNumber1
    ) {
      saveCurrentDraft();
      const opened = await selectPageFor(
        documentHandle,
        id,
        pages,
        hit.pageNumber1,
        generation,
      );
      if (
        !opened
        || presentationGeneration !== searchRequestGeneration
        || presentationDraftRevision !== draftRevision
        || generation !== loadGeneration
        || id !== sessionId
        || documentHandle !== pdfDocument
      ) {
        return false;
      }
    }

    if (
      $("original-text").value.trim() === ""
      || currentPage?.textState !== "ExtractableText"
    ) {
      invalidatePdfOriginalLocation(
        "本物理页没有可提取文本层；未在原页高亮，也不会启动 OCR。",
      );
      return false;
    }
    if (hit.textSource === "draft") {
      const currentDraft = drafts.get(id, hit.pageNumber1);
      if (
        currentDraft === null
        || normalizeProofreadTextForTextarea(
          $("edited-text").value,
        ) !== normalizeProofreadTextForTextarea(currentDraft)
      ) {
        invalidatePdfOriginalLocation(
          "当前校对草稿已变化；未在原页高亮，请重新查找。",
        );
        return false;
      }
    } else if (
      hit.textSource !== "extracted"
      || drafts.get(id, hit.pageNumber1) !== null
    ) {
      invalidatePdfOriginalLocation(
        "当前命中与已加载校正文稿不一致；未在原页高亮，请重新查找。",
      );
      return false;
    }
    if (
      presentationGeneration !== searchRequestGeneration
      || presentationDraftRevision !== draftRevision
      || generation !== loadGeneration
      || id !== sessionId
      || documentHandle !== pdfDocument
      || currentPage?.pageNumber1 !== hit.pageNumber1
      || loadedPageNumber1 !== hit.pageNumber1
    ) {
      return false;
    }

    const intent = {
      generation: ++pdfLocationGeneration,
      loadGeneration: generation,
      sessionId: id,
      pageNumber1: hit.pageNumber1,
      draftRevision: presentationDraftRevision,
      textSource: hit.textSource,
      originalText: $("original-text").value,
      currentText: hit.textSource === "draft"
        ? drafts.get(id, hit.pageNumber1)
          ?? $("edited-text").value
        : $("original-text").value,
      hit: {
        startIndex: hit.startIndex,
        length: hit.length,
        matchedText: hit.matchedText,
      },
    };
    pdfLocationIntent = intent;
    clearPdfOriginalLocationVisuals();
    return await renderPdfOriginalLocation(intent);
  } catch (error) {
    if (generation === loadGeneration && id === sessionId) {
      invalidatePdfOriginalLocation(
        `原页定位失败：${error.message}；未高亮，校对稿和导出状态不变。`,
      );
    }
    return false;
  }
}

function renderSearchResults(
  result,
  presentationGeneration,
  presentationDraftRevision,
) {
  $("search-results").replaceChildren();
  let summary = result.truncated
    ? `在 ${result.searchedPageCount} 个可提取文本页中共找到 ` +
      `${result.totalHitCount} 个命中，涉及 ${result.matchedPageCount} 个物理页；` +
      `当前显示前 ${result.displayedHitCount} 条。`
    : `在 ${result.searchedPageCount} 个可提取文本页中找到 ` +
      `${result.totalHitCount} 个命中，涉及 ${result.matchedPageCount} 个物理页。`;
  if (result.nonExtractablePageNumbers.length > 0) {
    summary +=
      ` 物理第 ${result.nonExtractablePageNumbers.join("、")} 页无可提取` +
      "文本层，未参与搜索，也不会作为 OCR 结果。";
  }
  setSearchState(summary, result.hits.length > 0 ? "passed" : "info");
  for (const hit of result.hits) {
    const item = document.createElement("li");
    const button = document.createElement("button");
    button.type = "button";
    button.className = "search-hit";
    button.textContent =
      `${pageIdentityLabel(hit)} · 第 ${hit.startIndex + 1} 个字符：` +
      hit.snippet;
    button.onclick = async () => {
      const generation = loadGeneration;
      const id = sessionId;
      const documentHandle = pdfDocument;
      const sameLoadedPage =
        currentPage?.pageNumber1 === hit.pageNumber1
        && loadedPageNumber1 === hit.pageNumber1;
      if (
        presentationGeneration !== searchRequestGeneration
        || presentationDraftRevision !== draftRevision
        || generation !== loadGeneration
        || !id
        || id !== sessionId
        || !documentHandle
        || ($("search-query").value ?? "").trim() !== result.query
      ) return;
      try {
        invalidateModifiedPageNavigation();
        if (!sameLoadedPage) {
          saveCurrentDraft();
          const opened = await selectPageFor(
            documentHandle,
            id,
            pages,
            hit.pageNumber1,
            generation,
          );
          if (!opened) {
            if (
              presentationGeneration === searchRequestGeneration
              && presentationDraftRevision === draftRevision
              && generation === loadGeneration
              && id === sessionId
            ) {
              setSearchState(
                "命中已失效；来源或物理页已经变化，请重新查找。",
                "failed",
              );
            }
            return;
          }
        }
        if (
          presentationGeneration !== searchRequestGeneration
          || presentationDraftRevision !== draftRevision
          || generation !== loadGeneration
          || id !== sessionId
          || documentHandle !== pdfDocument
          || ($("search-query").value ?? "").trim() !== result.query
        ) return;
        if (selectLoadedSearchHit(id, hit)) {
          setSearchState(
            `已在校正文稿中选中${pageIdentityLabel(hit)}的命中文本 ` +
            `${JSON.stringify(hit.matchedText)}；可直接继续编辑。` +
            `命中文本来自${hit.textSource === "draft"
              ? "当前未导出草稿"
              : "提取文本"}。`,
            "passed",
          );
        } else {
          setSearchState(
            "命中文本或当前页草案已变化，未移动校正文稿光标；请重新查找。",
            "failed",
          );
        }
      } catch (error) {
        if (
          presentationGeneration === searchRequestGeneration
          && presentationDraftRevision === draftRevision
          && generation === loadGeneration
          && id === sessionId
        ) {
          setSearchState(`打开命中页失败：${error.message}`, "failed");
        }
      }
    };
    const originalPageButton = document.createElement("button");
    originalPageButton.type = "button";
    originalPageButton.className = "search-hit-page secondary";
    originalPageButton.textContent = "在原页定位";
    originalPageButton.setAttribute(
      "aria-label",
      `在原始 PDF ${pageIdentityLabel(hit)}定位命中文本`,
    );
    originalPageButton.onclick = async () => {
      const currentGeneration = loadGeneration;
      const currentSessionId = sessionId;
      const located = await locateLoadedSearchHitInOriginalPage(
        hit,
        presentationGeneration,
        presentationDraftRevision,
        result.query,
      );
      if (!located) {
        if (
          presentationGeneration === searchRequestGeneration
          && presentationDraftRevision === draftRevision
          && loadGeneration === currentGeneration
          && sessionId === currentSessionId
        ) {
          setSearchState(
            "原页定位未产生可靠高亮；校正文稿中的直接选区入口仍可用。",
            "failed",
          );
        }
      }
    };
    item.append(button, originalPageButton);
    $("search-results").append(item);
  }
}
$("search-button").onclick = async () => {
  saveCurrentDraft();
  const generation = loadGeneration;
  const id = sessionId;
  const requestGeneration = ++searchRequestGeneration;
  const query = $("search-query").value.trim();
  $("search-results").replaceChildren();
  if (!id) {
    setSearchState("请先载入并核验 PDF 与提取文件。", "failed");
    return;
  }
  if (query === "") {
    setSearchState("请输入要查找的文字。", "failed");
    return;
  }
  searchInFlight = true;
  syncSearchButton();
  setSearchState("正在读取当前来源的逐物理页校正文稿…");
  try {
    const corpusPages = await loadProofreadCorpus(id, generation);
    if (corpusPages === null) return;
    if (
      requestGeneration !== searchRequestGeneration
      || generation !== loadGeneration
      || id !== sessionId
    ) return;
    const result = searchProofreadPages(
      corpusPages,
      drafts.snapshot(id),
      query,
    );
    renderSearchResults(result, requestGeneration, draftRevision);
  } catch (error) {
    if (
      requestGeneration === searchRequestGeneration
      && generation === loadGeneration
      && id === sessionId
    ) {
      setSearchState(`查找失败：${error.message}`, "failed");
    }
  } finally {
    if (requestGeneration === searchRequestGeneration) {
      searchInFlight = false;
      syncSearchButton();
    }
  }
};
$("restore-original").onclick = restoreCurrentPageOriginal;
$("undo-restore-original").onclick = undoCurrentPageRestore;
$("edited-text").oninput = () => {
  if (sessionId && currentPage && loadedPageNumber1 === currentPage.pageNumber1) {
    if (pageRestoreUndo) {
      invalidatePageRestoreUndo();
    }
    saveCurrentDraft();
    setPageState("本页草稿已暂存在当前本地会话；切换物理页后返回会恢复。","info");
    invalidateSearchPresentation("校正文稿已改变；请重新查找。");
    invalidatePdfOriginalLocation(
      "校正文稿已改变；原页定位高亮已清除。",
    );
  }
  syncBatchExportButton();
};
$("search-query").oninput = () => {
  invalidateSearchPresentation("关键词已改变；请重新查找。");
};
$("export").onclick = async () => {
  const generation = loadGeneration;
  const id = sessionId;
  const page = currentPage;
  if (!id || !page || loadedPageNumber1 !== page.pageNumber1 || page.textState !== "ExtractableText") {
    setResult("只有已载入的可提取文本页可以导出。", "failed");
    return;
  }
  if (!beginExclusiveExport()) return;
  const request = gate.begin(id, page.pageNumber1);
  const text = $("edited-text").value;
  setResult("正在生成新的校对结果…");
  try {
    const value = await jsonRequest(`/api/sessions/${id}/export`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        pageNumber1: page.pageNumber1,
        text,
      }),
    });
    if (
      generation !== loadGeneration
      || id !== sessionId
      || loadedPageNumber1 !== page.pageNumber1
      || currentPage?.pageNumber1 !== page.pageNumber1
      || !gate.accepts(request, id, page.pageNumber1)
    ) return;
    const link = document.createElement("a");
    link.href = value.downloadUrl;
    link.download = pathFileName(value.outputPath);
    link.textContent = "下载新的校对结果 JSON";
    link.className = "download";
    $("result").replaceChildren(
      document.createTextNode(`已导出物理第 ${value.pageNumber1} 页；原 PDF 和提取文件未修改。`),
      document.createElement("br"),
      link,
      document.createElement("br"),
      document.createTextNode(`本地结果：${value.outputPath}`),
    );
    $("result").dataset.state = "passed";
    markRecoverableDraftPage(
      page.pageNumber1,
      text,
      $("original-text").value,
    );
  } catch (error) {
    if (generation === loadGeneration && id === sessionId && loadedPageNumber1 === page.pageNumber1) {
      setResult(`导出失败：${error.message}`, "failed");
    }
  } finally {
    finishExclusiveExport(generation, id);
  }
};
$("export-all").onclick = async () => {
  const generation = loadGeneration;
  const id = sessionId;
  if (exportInFlight) return;
  if (!id || pages.length === 0) {
    setResult("请先载入并核验 PDF 与提取文件。", "failed");
    return;
  }
  saveCurrentDraft();
  const snapshot = drafts.snapshot(id);
  if (snapshot.length === 0) {
    setResult("当前会话还没有已修改的页草稿。", "failed");
    return;
  }
  if (!beginExclusiveExport()) return;
  setResult("正在核验并另存全部已修改物理页…");
  try {
    const value = await jsonRequest(`/api/sessions/${id}/export-batch`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ pages: snapshot }),
    });
    if (generation !== loadGeneration || id !== sessionId) return;
    const pageList = value.correctedPages
      .map((page) => `物理第 ${page.pageNumber1} 页`)
      .join("、");
    const link = document.createElement("a");
    link.href = value.downloadUrl;
    link.download = pathFileName(value.outputPath);
    link.textContent = "下载一次另存结果 JSON";
    link.className = "download";
    $("result").replaceChildren(
      document.createTextNode(
        `已另存 ${value.correctedPages.length} 个已修改物理页：${pageList}；原 PDF 和提取文件未修改。`,
      ),
      document.createElement("br"),
      link,
      document.createElement("br"),
      document.createTextNode(`本地结果：${value.outputPath}`),
    );
    $("result").dataset.state = "passed";
    markRecoverableDraftSnapshot(snapshot);
  } catch (error) {
    if (generation === loadGeneration && id === sessionId) {
      setResult(`一次另存失败：${error.message}`, "failed");
    }
  } finally {
    finishExclusiveExport(generation, id);
  }
};
$("copy-all").onclick = async () => {
  if (copyInFlight || importInFlight || exportInFlight) return;
  const generation = loadGeneration;
  const id = sessionId;
  if (!id) {
    setResult("请先载入并核验 PDF 与提取文件。", "failed");
    return;
  }
  if (corpusPreparationInFlight) {
    setCopyState("整份复制语料仍在准备；按钮暂不可用。", "info");
    return;
  }
  if (searchCorpusSessionId !== id || searchCorpusPages === null) {
    setCopyState(
      "整份复制语料尚未准备；正在重试。本次未写剪贴板，准备好后请再次点击。",
      "info",
    );
    void prepareProofreadCorpus(id, generation);
    return;
  }
  saveCurrentDraft();
  let composed;
  try {
    composed = composeProofreadText(
      searchCorpusPages,
      drafts.snapshot(id),
    );
  } catch (error) {
    setResult(
      `复制准备失败：${error.message}；当前草稿和原剪贴板保持不变。`,
      "failed",
    );
    return;
  }
  if (composed.text.length === 0) {
    setResult(
      "当前来源没有可复制的非空校正文稿；原剪贴板未修改。",
      "failed",
    );
    return;
  }
  if (
    typeof globalThis.navigator?.clipboard?.writeText !== "function"
  ) {
    setResult(
      "复制失败：浏览器未提供剪贴板写入能力；当前草稿和原剪贴板保持不变。",
      "failed",
    );
    return;
  }
  if (generation !== loadGeneration || id !== sessionId) return;
  copyInFlight = true;
  $("export").disabled = true;
  $("result-file").disabled = true;
  syncImportButton();
  syncBatchExportButton();
  syncCopyButton();
  setResult("正在写入系统剪贴板…");
  try {
    const write = globalThis.navigator.clipboard.writeText(composed.text);
    await write;
    if (generation !== loadGeneration || id !== sessionId) return;
    setResult(
      `已复制 ${composed.pageCount} 个可文本物理页的当前校正文稿。`,
      "passed",
    );
  } catch (error) {
    if (generation === loadGeneration && id === sessionId) {
      const permissionDenied =
        error?.name === "NotAllowedError"
        || error?.name === "SecurityError";
      setResult(
        permissionDenied
          ? "复制失败：浏览器未授权剪贴板写入；当前草稿和原剪贴板保持不变。"
          : `复制失败：${error?.message ?? String(error)}；当前草稿和原剪贴板保持不变。`,
        "failed",
      );
    }
  } finally {
    if (generation === loadGeneration && id === sessionId) {
      copyInFlight = false;
      $("result-file").disabled = false;
      if (
        currentPage
        && loadedPageNumber1 === currentPage.pageNumber1
        && currentPage.textState === "ExtractableText"
      ) {
        $("export").disabled = false;
      }
      syncImportButton();
      syncBatchExportButton();
      syncCopyButton();
    }
  }
};
function pathFileName(value) {
  return String(value).split(/[\\/]/).pop() || "proofread.json";
}
$("import-result").onclick = async () => {
  const generation = loadGeneration;
  const id = sessionId;
  const file = $("result-file").files?.[0];
  if (!id) {
    setStatus("请先载入并核验 PDF 与提取文件。", "failed");
    return;
  }
  if (!file) {
    setStatus("请选择要继续编辑的旧校对结果 JSON。", "failed");
    return;
  }
  await importPriorResult(file, id, generation);
};
function lockProofreadControls() {
  const previous = new Map();
  for (const id of [
    "pdf-file",
    "extraction-file",
    "load",
    "page-select",
    "zoom-select",
    "modified-pages-select",
    "modified-pages-jump",
    "restore-original",
    "undo-restore-original",
    "edited-text",
    "export",
    "export-all",
    "search-query",
    "search-button",
    "copy-all",
    "result-file",
    "import-result",
    "shutdown",
  ]) {
    const element = $(id);
    previous.set(id, element.disabled);
    element.disabled = true;
  }
  return previous;
}
function restoreProofreadControls(previous) {
  for (const [id, disabled] of previous) {
    $(id).disabled = disabled;
  }
  syncImportButton();
  syncBatchExportButton();
  syncCopyButton();
  syncSearchButton();
  syncPageRestoreButtons();
}
$("shutdown").onclick = async () => {
  if (shutdownInFlight) return;
  if (exportInFlight || importInFlight || copyInFlight) {
    setStatus(
      "当前导出、复制或旧稿导入仍在进行；完成后再关闭本地入口。",
      "info",
    );
    return;
  }
  saveCurrentDraft();
  const unprotectedDraftCount = draftCountWithoutSnapshot();
  if (
    unprotectedDraftCount > 0
    && (
      typeof globalThis.confirm !== "function"
      || !globalThis.confirm(
        `当前会话有 ${unprotectedDraftCount} 页校对内容尚未形成可恢复快照。` +
        "关闭本地入口会丢失这些编辑；继续吗？",
      )
    )
  ) {
    setStatus("已取消关闭本地入口；当前草稿和页面保持不变。", "info");
    return;
  }

  shutdownInFlight = true;
    shutdownAccepted = false;
  const previousControls = lockProofreadControls();
  setStatus("正在请求停止本地校对入口…");
  try {
    const response = await fetch("/api/shutdown", { method: "POST" });
    const body = await response.json().catch(() => ({}));
    if (!response.ok || body?.status !== "stopping") {
      throw new Error(
        body?.code
        ?? `shutdown_response_${response.status || "unknown"}`,
      );
    }
    shutdownAccepted = true;
    syncBeforeUnloadGuard();
    setStatus(
      "本地入口已接受停止请求，可以关闭此页面。",
      "passed",
    );
  } catch (error) {
    shutdownInFlight = false;
    restoreProofreadControls(previousControls);
    setStatus(
      `停止本地校对入口失败：${error?.message ?? String(error)}；` +
      "当前页面和草稿保持不变。",
      "failed",
    );
  }
};
$("pdf-file").onchange = handlePendingSourceSelection;
$("extraction-file").onchange = handlePendingSourceSelection;
$("result-file").onchange = () => {
  syncImportButton();
  setStatus(
    sessionId
      ? "旧校对结果已选择；点击“导入旧校对稿”核对并恢复草稿。"
      : "旧校对结果已选择；连同 PDF 和提取 JSON 点击“载入并核验来源”。",
  );
};
function cleanupProofreadPage() {
  loadGeneration += 1;
  sourceIntentGeneration += 1;
  zoomRequestGeneration += 1;
  gate.clear();
  activeRenderTask?.cancel();
  sourcePreviewRenderTask?.cancel();
  activeRenderTask = null;
  sourcePreviewRenderTask = null;
  loadedPageNumber1 = null;
  pdfDocument?.destroy().catch(() => {});
  pdfDocument = null;
  invalidatePageRestoreUndo();
}
addEventListener("pagehide", (event) => {
  if (event?.persisted === true) return;
  cleanupProofreadPage();
});
syncBeforeUnloadGuard();
setCopyState("载入来源后准备整份复制语料。", "info");
setZoomState(
  "原页预览 100%；载入物理页后可切换 150% 或 200%。",
  "info",
);
updateSourceState();
syncCopyButton();
syncPageRestoreButtons();
