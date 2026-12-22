export function composeProofreadText(pages, drafts) {
  const draftByPage = new Map(
    (Array.isArray(drafts) ? drafts : [])
      .filter((item) => Number.isInteger(item?.pageNumber1)
        && item.pageNumber1 > 0
        && typeof item.text === "string")
      .map((item) => [item.pageNumber1, item.text]),
  );
  const orderedPages = (Array.isArray(pages) ? pages : [])
    .filter((page) => Number.isInteger(page?.pageNumber1)
      && page.pageNumber1 > 0)
    .slice()
    .sort((left, right) => left.pageNumber1 - right.pageNumber1);
  const seenPages = new Set();
  const chunks = [];
  for (const page of orderedPages) {
    if (seenPages.has(page.pageNumber1)) {
      throw new Error(
        `Duplicate physical page ${page.pageNumber1} in proofread corpus.`,
      );
    }
    seenPages.add(page.pageNumber1);
    if (page.textState !== "ExtractableText") continue;
    if (typeof page.text !== "string") {
      throw new Error(
        `Physical page ${page.pageNumber1} has invalid extractable text.`,
      );
    }
    const text = draftByPage.has(page.pageNumber1)
      ? draftByPage.get(page.pageNumber1)
      : page.text;
    if (text.trim().length === 0) continue;
    chunks.push(text);
  }
  return {
    text: chunks.join("\n\n"),
    pageCount: chunks.length,
  };
}
