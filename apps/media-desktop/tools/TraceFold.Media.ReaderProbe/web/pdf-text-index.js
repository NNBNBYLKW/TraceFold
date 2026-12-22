export const MAX_PDF_SEARCH_PAGES = 500;
export const MAX_PDF_SEARCH_CHARACTERS = 8 * 1024 * 1024;
export const MAX_PDF_SEARCH_QUERY_CHARACTERS = 128;

export function assemblePageText(items) {
  let text = "";
  for (const item of items ?? []) {
    if (typeof item?.str !== "string") continue;
    text += item.str;
    if (item.hasEOL) text += "\n";
  }
  return text.replaceAll("\r\n", "\n").replaceAll("\r", "\n");
}

export function pageTextState(items) {
  return (items ?? []).some(
    (item) => typeof item?.str === "string" && item.str.trim(),
  )
    ? "ExtractableText"
    : "NoExtractableText";
}

function normalizedPageLabels(documentPageCount, labels) {
  if (
    labels !== null &&
    labels !== undefined &&
    (!Array.isArray(labels) ||
      (labels.length !== 0 && labels.length !== documentPageCount))
  ) {
    throw Error("PDF page labels do not match the document page count.");
  }
  return Array.from(
    { length: documentPageCount },
    (_, index) => labels?.[index] ?? null,
  );
}

export async function buildPdfTextIndex(document, labels = null, limits = {}) {
  const pageLimit = limits.pageLimit ?? MAX_PDF_SEARCH_PAGES;
  const characterLimit =
    limits.characterLimit ?? MAX_PDF_SEARCH_CHARACTERS;
  if (!Number.isInteger(document?.numPages) || document.numPages < 0)
    throw Error("PDF document page count is unavailable.");
  if (document.numPages > pageLimit)
    throw Error(
      `Unsupported: PDF text search is bounded to ${pageLimit} pages.`,
    );

  const pageLabels = normalizedPageLabels(document.numPages, labels);
  const labelCounts = new Map();
  for (const label of pageLabels) {
    if (label !== null)
      labelCounts.set(label, (labelCounts.get(label) ?? 0) + 1);
  }

  const pages = [];
  let indexedCharacters = 0;
  for (let pageIndex0 = 0; pageIndex0 < document.numPages; pageIndex0 += 1) {
    let page;
    try {
      page = await document.getPage(pageIndex0 + 1);
      const content = await page.getTextContent();
      const text = assemblePageText(content.items);
      indexedCharacters += text.length;
      if (indexedCharacters > characterLimit)
        throw Error(
          `Unsupported: PDF extracted text exceeds ${characterLimit} characters.`,
        );
      const pageLabel = pageLabels[pageIndex0];
      pages.push({
        pageIndex0,
        pageNumber1: pageIndex0 + 1,
        pageLabel,
        labelOccurrences:
          pageLabel === null ? null : (labelCounts.get(pageLabel) ?? 0),
        labelIsUnique:
          pageLabel === null ? null : labelCounts.get(pageLabel) === 1,
        textState: pageTextState(content.items),
        text,
      });
    } catch (error) {
      if (
        String(error?.message).startsWith("Unsupported: PDF extracted text")
      )
        throw error;
      throw Error(
        `PDF.js could not index text from pageIndex0=${pageIndex0}: ${error?.message ?? error}`,
        { cause: error },
      );
    } finally {
      try {
        page?.cleanup();
      } catch {
        // Page cleanup is best effort and does not authorize a partial index.
      }
    }
  }
  return { pages, indexedCharacters };
}

export function searchPdfTextIndex(index, queryText) {
  const query = typeof queryText === "string" ? queryText.trim() : "";
  if (
    query.length < 1 ||
    query.length > MAX_PDF_SEARCH_QUERY_CHARACTERS
  )
    throw Error(
      `PDF text query must contain 1..${MAX_PDF_SEARCH_QUERY_CHARACTERS} trimmed characters.`,
    );
  const pages = Array.isArray(index) ? index : index?.pages;
  if (!Array.isArray(pages) || pages.length > MAX_PDF_SEARCH_PAGES)
    throw Error(
      `PDF text index must contain at most ${MAX_PDF_SEARCH_PAGES} pages.`,
    );

  const escapedQuery = query.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  let queryPattern;
  try {
    queryPattern = new RegExp(escapedQuery, "giu");
  } catch (error) {
    throw Error(`PDF text query cannot be matched as Unicode text: ${error?.message ?? error}`);
  }
  const hits = [];
  const seen = new Set();
  let indexedCharacters = 0;
  let textPages = 0;
  for (const [position, page] of pages.entries()) {
    if (
      !Number.isInteger(page?.pageIndex0) ||
      page.pageIndex0 < 0 ||
      !Number.isInteger(page?.pageNumber1) ||
      page.pageNumber1 !== page.pageIndex0 + 1 ||
      typeof page?.text !== "string" ||
      page.pageIndex0 !== position
    )
      throw Error("Invalid PDF page-text index entry.");
    if (seen.has(page.pageIndex0))
      throw Error("Duplicate PDF page-text index entry.");
    seen.add(page.pageIndex0);
    indexedCharacters += page.text.length;
    if (indexedCharacters > MAX_PDF_SEARCH_CHARACTERS)
      throw Error(
        `PDF extracted text exceeds ${MAX_PDF_SEARCH_CHARACTERS} characters.`,
      );
    if (page.textState === "ExtractableText") textPages += 1;

    let count = 0;
    let first = -1;
    let firstMatchLength = 0;
    queryPattern.lastIndex = 0;
    for (
      let match = queryPattern.exec(page.text);
      match !== null;
      match = queryPattern.exec(page.text)
    ) {
      if (first < 0) {
        first = match.index;
        firstMatchLength = match[0].length;
      }
      count += 1;
    }
    if (count === 0) continue;
    const pageLabel = page.pageLabel ?? null;
    hits.push({
      pageIndex0: page.pageIndex0,
      pageNumber1: page.pageNumber1,
      pageLabel,
      labelOccurrences: page.labelOccurrences ?? null,
      labelIsUnique:
        pageLabel === null ? null : page.labelOccurrences === 1,
      matchCount: count,
      snippet: page.text.slice(
        Math.max(0, first - 24),
        Math.min(page.text.length, first + firstMatchLength + 48),
      ),
    });
  }

  return {
    query,
    hits,
    pages: pages.length,
    textPages,
    noTextPages: pages.length - textPages,
    matchPageCount: hits.length,
    ocr: false,
  };
}

export function describePdfTextMatchLocation(hit) {
  if (
    !Number.isInteger(hit?.pageIndex0) ||
    hit.pageIndex0 < 0 ||
    hit.pageNumber1 !== hit.pageIndex0 + 1
  )
    throw Error("Invalid PDF text-search hit.");
  const physical = `physical page ${hit.pageNumber1} (pageIndex0=${hit.pageIndex0})`;
  if (hit.pageLabel === null || hit.pageLabel === undefined)
    return `${physical}; no display label`;
  if ((hit.labelOccurrences ?? 0) > 1)
    return `${physical}; display label ${JSON.stringify(hit.pageLabel)} repeats on ${hit.labelOccurrences} pages`;
  return `${physical}; display label ${JSON.stringify(hit.pageLabel)}`;
}

export async function navigatePdfTextHit(reader, hit, query) {
  if (!reader || typeof reader.go !== "function")
    throw Error("Open the selected PDF before opening a text-search hit.");
  if (
    !Number.isInteger(hit?.pageIndex0) ||
    hit.pageIndex0 < 0 ||
    hit.pageNumber1 !== hit.pageIndex0 + 1
  )
    throw Error("Invalid PDF text-search hit.");
  const normalizedQuery =
    typeof query === "string" ? query.trim().toLocaleLowerCase("en-US") : "";
  if (!normalizedQuery)
    throw Error("The PDF text-search query is unavailable.");

  await reader.go({ pageIndex0: hit.pageIndex0 });
  const actual = reader.locator();
  if (
    actual?.format !== "pdf" ||
    actual.pageIndex0 !== hit.pageIndex0 ||
    actual.pageNumber1 !== hit.pageNumber1
  )
    throw Error(
      `PDF text-search navigation mismatch: expected pageIndex0=${hit.pageIndex0}, got ${JSON.stringify(actual)}.`,
    );
  if (
    typeof reader.currentPageText !== "string" ||
    !reader.currentPageText
      .toLocaleLowerCase("en-US")
      .includes(normalizedQuery)
  )
    throw Error(
      `PDF pageIndex0=${hit.pageIndex0} rendered without the expected search text.`,
    );
  return {
    hit,
    actual,
    matched: true,
    contentVerified:
      "Search text is present in the rendered PDF text layer; OCR was not used.",
  };
}

export function renderPdfTextSearchResults(
  container,
  result,
  activate,
  documentObject = globalThis.document,
) {
  if (!container || typeof container.replaceChildren !== "function")
    throw Error("PDF text-search result container is unavailable.");
  if (!documentObject || typeof documentObject.createElement !== "function")
    throw Error("PDF text-search document is unavailable.");
  container.replaceChildren();
  const buttons = [];
  for (const hit of result?.hits ?? []) {
    const location = describePdfTextMatchLocation(hit);
    const button = documentObject.createElement("button");
    button.type = "button";
    button.className = "pdf-search-hit";
    button.dataset.pageIndex0 = String(hit.pageIndex0);
    button.dataset.pageNumber1 = String(hit.pageNumber1);
    button.setAttribute(
      "aria-label",
      `Open PDF ${location}; ${hit.matchCount} text ${hit.matchCount === 1 ? "match" : "matches"}`,
    );
    const heading = documentObject.createElement("span");
    heading.className = "pdf-search-hit-heading";
    heading.textContent = `${location} · ${hit.matchCount} ${hit.matchCount === 1 ? "match" : "matches"}`;
    const snippet = documentObject.createElement("span");
    snippet.className = "pdf-search-hit-snippet";
    snippet.textContent = hit.snippet;
    button.append(heading, snippet);
    button.onclick = () => activate?.(hit);
    buttons.push(button);
    container.append(button);
  }
  return buttons;
}
