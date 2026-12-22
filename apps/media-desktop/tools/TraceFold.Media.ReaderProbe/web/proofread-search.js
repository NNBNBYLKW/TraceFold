export const MAX_PROOFREAD_SEARCH_RESULTS = 100;

export function normalizeProofreadTextForTextarea(value) {
  return typeof value === "string" ? value.replace(/\r\n?/g, "\n") : "";
}

function splitsUtf16Pair(text, index) {
  if (index <= 0 || index >= text.length) return false;
  const before = text.charCodeAt(index - 1);
  const after = text.charCodeAt(index);
  return before >= 0xD800
    && before <= 0xDBFF
    && after >= 0xDC00
    && after <= 0xDFFF;
}

export function resolveProofreadSearchHitSelection(text, hit) {
  const normalizedText = normalizeProofreadTextForTextarea(text);
  if (
    !Number.isInteger(hit?.startIndex)
    || !Number.isInteger(hit?.length)
    || hit.startIndex < 0
    || hit.length <= 0
    || typeof hit?.matchedText !== "string"
    || hit.matchedText.length !== hit.length
  ) {
    return null;
  }
  const endIndex = hit.startIndex + hit.length;
  if (
    endIndex > normalizedText.length
    || splitsUtf16Pair(normalizedText, hit.startIndex)
    || splitsUtf16Pair(normalizedText, endIndex)
    || normalizedText.slice(hit.startIndex, endIndex) !== hit.matchedText
  ) {
    return null;
  }
  return {
    text: normalizedText,
    startIndex: hit.startIndex,
    endIndex,
    matchedText: hit.matchedText,
  };
}

export function mapPdfTextSearchHitToItems(
  items,
  expectedPageText,
  hit,
) {
  const expectedText = normalizeProofreadTextForTextarea(
    expectedPageText,
  );
  if (
    !Number.isInteger(hit?.startIndex)
    || !Number.isInteger(hit?.length)
    || hit.startIndex < 0
    || hit.length <= 0
    || typeof hit?.matchedText !== "string"
  ) {
    return { status: "invalid_hit" };
  }
  const endIndex = hit.startIndex + hit.length;
  if (
    endIndex > expectedText.length
    || expectedText.slice(hit.startIndex, endIndex)
      !== hit.matchedText
    || splitsUtf16Pair(expectedText, hit.startIndex)
    || splitsUtf16Pair(expectedText, endIndex)
  ) {
    return { status: "text_mismatch" };
  }

  let cursor = 0;
  let assembled = "";
  const itemRanges = [];
  for (const item of Array.isArray(items) ? items : []) {
    if (typeof item?.str !== "string") continue;
    if (item.str.includes("\r")) {
      return { status: "unsupported_line_breaks" };
    }
    const stringItemOrdinal = itemRanges.length;
    const start = cursor;
    assembled += item.str;
    cursor += item.str.length;
    itemRanges.push({
      stringItemOrdinal,
      start,
      end: cursor,
      length: item.str.length,
    });
    if (item.hasEOL) {
      assembled += "\n";
      cursor += 1;
    }
  }
  if (assembled !== expectedText) {
    return { status: "text_mismatch" };
  }

  const visibleItems = itemRanges.filter(
    (item) =>
      item.length > 0
      && item.start < endIndex
      && item.end > hit.startIndex,
  );
  if (visibleItems.length === 0) {
    return { status: "no_visible_text" };
  }
  return {
    status: "mapped",
    startIndex: hit.startIndex,
    endIndex,
    matchedText: hit.matchedText,
    items: visibleItems.map((item, index) => ({
      stringItemOrdinal: item.stringItemOrdinal,
      startOffsetInItem: index === 0
        ? Math.max(0, hit.startIndex - item.start)
        : 0,
      endOffsetInItem: index === visibleItems.length - 1
        ? Math.min(item.length, endIndex - item.start)
        : item.length,
    })),
  };
}

function findUniqueWholeLine(text, line) {
  let count = 0;
  let start = -1;
  let cursor = 0;
  while (cursor <= text.length) {
    const lineBreak = text.indexOf("\n", cursor);
    const end = lineBreak < 0 ? text.length : lineBreak;
    if (text.slice(cursor, end) === line) {
      count += 1;
      if (start < 0) start = cursor;
      if (count > 1) break;
    }
    if (lineBreak < 0) break;
    cursor = lineBreak + 1;
  }
  return {count, start};
}

export function mapPdfTextSearchHitToItemsUsingUniqueLine(
  items,
  originalPageText,
  currentPageText,
  hit,
) {
  const originalText = normalizeProofreadTextForTextarea(
    originalPageText,
  );
  const currentText = normalizeProofreadTextForTextarea(
    currentPageText,
  );
  if (
    !Number.isInteger(hit?.startIndex)
    || !Number.isInteger(hit?.length)
    || hit.startIndex < 0
    || hit.length <= 0
    || typeof hit?.matchedText !== "string"
    || hit.matchedText.length !== hit.length
  ) {
    return {status: "invalid_hit"};
  }
  const hitEnd = hit.startIndex + hit.length;
  if (
    hitEnd > currentText.length
    || currentText.slice(hit.startIndex, hitEnd)
      !== hit.matchedText
    || splitsUtf16Pair(currentText, hit.startIndex)
    || splitsUtf16Pair(currentText, hitEnd)
  ) {
    return {status: "text_mismatch"};
  }

  const lineStart =
    currentText.lastIndexOf("\n", hit.startIndex - 1) + 1;
  const followingBreak = currentText.indexOf("\n", hit.startIndex);
  const lineEnd = followingBreak < 0
    ? currentText.length
    : followingBreak;
  if (hit.startIndex < lineStart || hitEnd > lineEnd) {
    return {status: "cross_line"};
  }
  const line = currentText.slice(lineStart, lineEnd);
  if (line.length === 0) {
    return {status: "empty_line"};
  }

  const currentLine = findUniqueWholeLine(currentText, line);
  if (currentLine.count !== 1) {
    return {status: "ambiguous_current_line"};
  }
  const originalLine = findUniqueWholeLine(originalText, line);
  if (originalLine.count === 0) {
    return {status: "missing_original_line"};
  }
  if (originalLine.count !== 1) {
    return {status: "ambiguous_original_line"};
  }

  const originalStart =
    originalLine.start + hit.startIndex - lineStart;
  if (
    originalStart < 0
    || originalStart + hit.length > originalText.length
    || originalText.slice(
      originalStart,
      originalStart + hit.length,
    ) !== hit.matchedText
  ) {
    return {status: "text_mismatch"};
  }

  const mapped = mapPdfTextSearchHitToItems(
    items,
    originalText,
    {
      ...hit,
      startIndex: originalStart,
    },
  );
  return mapped.status === "mapped"
    ? {
      ...mapped,
      uniqueWholeLine: true,
      originalStartIndex: originalStart,
    }
    : mapped;
}

export function createPdfTextRangeForItems(
  textDivs,
  mapping,
  documentObject = globalThis.document,
) {
  if (mapping?.status !== "mapped" || mapping.items.length === 0) {
    return null;
  }
  const first = mapping.items[0];
  const last = mapping.items[mapping.items.length - 1];
  const startNode = textDivs?.[first.stringItemOrdinal]?.firstChild;
  const endNode = textDivs?.[last.stringItemOrdinal]?.firstChild;
  if (
    !startNode
    || !endNode
    || typeof documentObject?.createRange !== "function"
  ) {
    return null;
  }
  try {
    const range = documentObject.createRange();
    range.setStart(startNode, first.startOffsetInItem);
    range.setEnd(endNode, last.endOffsetInItem);
    return range;
  } catch {
    return null;
  }
}

export function collectPdfTextHighlightRects(range, pageRect) {
  const pageLeft = Number(pageRect?.left);
  const pageTop = Number(pageRect?.top);
  const pageRight = Number(pageRect?.right);
  const pageBottom = Number(pageRect?.bottom);
  if (
    ![pageLeft, pageTop, pageRight, pageBottom].every(Number.isFinite)
    || pageRight <= pageLeft
    || pageBottom <= pageTop
    || typeof range?.getClientRects !== "function"
  ) {
    return [];
  }
  const highlights = [];
  for (const rect of range.getClientRects()) {
    const left = Number(rect?.left ?? rect?.x);
    const top = Number(rect?.top ?? rect?.y);
    const rawRight = Number(rect?.right);
    const rawBottom = Number(rect?.bottom);
    const right = Number.isFinite(rawRight)
      ? rawRight
      : left + Number(rect?.width);
    const bottom = Number.isFinite(rawBottom)
      ? rawBottom
      : top + Number(rect?.height);
    const clippedLeft = Math.max(left, pageLeft);
    const clippedTop = Math.max(top, pageTop);
    const clippedRight = Math.min(right, pageRight);
    const clippedBottom = Math.min(bottom, pageBottom);
    const width = clippedRight - clippedLeft;
    const height = clippedBottom - clippedTop;
    if (
      [left, top, right, bottom].every(Number.isFinite)
      && Number.isFinite(width)
      && Number.isFinite(height)
      && width >= 0.5
      && height >= 0.5
    ) {
      highlights.push({
        left: clippedLeft - pageLeft,
        top: clippedTop - pageTop,
        width,
        height,
      });
    }
  }
  return highlights;
}

function escapeRegExp(value) {
  return value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

function boundedSnippet(text, start, length) {
  const radius = 36;
  let visibleStart = Math.max(0, start - radius);
  let visibleEnd = Math.min(text.length, start + length + radius);
  if (
    visibleStart > 0
    && visibleStart < text.length
    && /[\uDC00-\uDFFF]/.test(text[visibleStart])
    && /[\uD800-\uDBFF]/.test(text[visibleStart - 1])
  ) {
    visibleStart += 1;
  }
  if (
    visibleEnd > 0
    && visibleEnd < text.length
    && /[\uDC00-\uDFFF]/.test(text[visibleEnd])
    && /[\uD800-\uDBFF]/.test(text[visibleEnd - 1])
  ) {
    visibleEnd -= 1;
  }
  return (visibleStart > 0 ? "…" : "")
    + text.slice(visibleStart, visibleEnd).replace(/\s+/g, " ")
    + (visibleEnd < text.length ? "…" : "");
}

export function searchProofreadPages(
  pages,
  drafts,
  query,
  options = {},
) {
  const maxResults = Number.isInteger(options.maxResults)
    ? Math.max(1, Math.min(options.maxResults, MAX_PROOFREAD_SEARCH_RESULTS))
    : MAX_PROOFREAD_SEARCH_RESULTS;
  const normalizedQuery = typeof query === "string" ? query.trim() : "";
  const draftByPage = new Map(
    (Array.isArray(drafts) ? drafts : [])
      .filter((item) => Number.isInteger(item?.pageNumber1)
        && typeof item.text === "string")
      .map((item) => [item.pageNumber1, item.text]),
  );
  if (normalizedQuery === "") {
    return {
      query: "",
      hits: [],
      displayedHitCount: 0,
      totalHitCount: 0,
      searchedPageCount: 0,
      matchedPageCount: 0,
      nonExtractablePageNumbers: [],
      truncated: false,
    };
  }

  const orderedPages = (Array.isArray(pages) ? pages : [])
    .filter((page) => Number.isInteger(page?.pageNumber1))
    .slice()
    .sort((left, right) => left.pageNumber1 - right.pageNumber1);
  const hits = [];
  const nonExtractablePageNumbers = [];
  const matchedPages = new Set();
  let searchedPageCount = 0;
  let totalHitCount = 0;
  let truncated = false;
  const expression = new RegExp(escapeRegExp(normalizedQuery), "giu");
  for (const page of orderedPages) {
    if (
      page.textState !== "ExtractableText"
      || typeof page.text !== "string"
    ) {
      nonExtractablePageNumbers.push(page.pageNumber1);
      continue;
    }
    searchedPageCount += 1;
    const draft = draftByPage.get(page.pageNumber1);
    const text = normalizeProofreadTextForTextarea(
      draft === undefined ? page.text : draft,
    );
    expression.lastIndex = 0;
    for (const match of text.matchAll(expression)) {
      totalHitCount += 1;
      const startIndex = match.index;
      matchedPages.add(page.pageNumber1);
      if (hits.length < maxResults) {
        hits.push({
          id: `${page.pageNumber1}:${startIndex}`,
          pageNumber1: page.pageNumber1,
          pageIndex0: page.pageIndex0 ?? page.pageNumber1 - 1,
          pageLabel: page.pageLabel ?? null,
          labelOccurrences: page.labelOccurrences ?? null,
          startIndex,
          length: match[0].length,
          matchedText: match[0],
          textSource: draft === undefined ? "extracted" : "draft",
          snippet: boundedSnippet(text, startIndex, match[0].length),
        });
      } else {
        truncated = true;
      }
    }
  }

  return {
    query: normalizedQuery,
    hits,
    displayedHitCount: hits.length,
    totalHitCount,
    searchedPageCount,
    matchedPageCount: matchedPages.size,
    nonExtractablePageNumbers,
    truncated,
  };
}
