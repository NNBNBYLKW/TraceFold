export function createPageDraftStore() {
  const values = new Map();
  const key = (sessionId, pageNumber1) => `${sessionId}:${pageNumber1}`;
  return {
    get(sessionId, pageNumber1) {
      if (!sessionId || !Number.isInteger(pageNumber1)) return null;
      const value = values.get(key(sessionId, pageNumber1));
      return value === undefined ? null : value;
    },
    save(sessionId, pageNumber1, text, originalText) {
      if (!sessionId || !Number.isInteger(pageNumber1) || typeof text !== "string") return;
      if (typeof originalText === "string" && text === originalText) {
        values.delete(key(sessionId, pageNumber1));
        return;
      }
      values.set(key(sessionId, pageNumber1), text);
    },
    snapshot(sessionId) {
      if (!sessionId) return [];
      const prefix = `${sessionId}:`;
      return [...values.entries()]
        .filter(([draftKey]) => draftKey.startsWith(prefix))
        .map(([draftKey, text]) => ({
          pageNumber1: Number(draftKey.slice(prefix.length)),
          text,
        }))
        .sort((left, right) => left.pageNumber1 - right.pageNumber1);
    },
    clearSession(sessionId) {
      for (const draftKey of values.keys()) {
        if (draftKey.startsWith(`${sessionId}:`)) values.delete(draftKey);
      }
    },
    replaceSession(sessionId, entries) {
      if (!sessionId || !Array.isArray(entries)) return;
      for (const draftKey of values.keys()) {
        if (draftKey.startsWith(`${sessionId}:`)) values.delete(draftKey);
      }
      for (const entry of entries) {
        if (
          !Number.isInteger(entry?.pageNumber1)
          || entry.pageNumber1 < 1
          || typeof entry.text !== "string"
        ) continue;
        values.set(key(sessionId, entry.pageNumber1), entry.text);
      }
    },
  };
}

export function listModifiedPages(pages, entries) {
  if (!Array.isArray(pages) || !Array.isArray(entries)) return [];
  const pagesByNumber = new Map(
    pages
      .filter((page) =>
        page?.textState === "ExtractableText"
        && Number.isInteger(page.pageNumber1))
      .map((page) => [page.pageNumber1, page]),
  );
  return entries
    .flatMap((entry) => {
      const page = pagesByNumber.get(entry?.pageNumber1);
      return page ? [page] : [];
    })
    .sort((left, right) => left.pageNumber1 - right.pageNumber1);
}
