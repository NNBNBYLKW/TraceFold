import assert from "node:assert/strict";
import {
  collectPdfTextHighlightRects,
  createPdfTextRangeForItems,
  mapPdfTextSearchHitToItems,
  mapPdfTextSearchHitToItemsUsingUniqueLine,
  normalizeProofreadTextForTextarea,
  resolveProofreadSearchHitSelection,
  searchProofreadPages,
} from "../web/proofread-search.js";

const pages = [
  {
    pageIndex0: 0,
    pageNumber1: 1,
    pageLabel: "1",
    labelOccurrences: 2,
    textState: "ExtractableText",
    text: "Chapter alpha\nLiteral [x] appears here.",
  },
  {
    pageIndex0: 1,
    pageNumber1: 2,
    pageLabel: "2",
    labelOccurrences: 1,
    textState: "NoExtractableText",
    text: "ghost-only image description",
  },
  {
    pageIndex0: 2,
    pageNumber1: 3,
    pageLabel: "1",
    labelOccurrences: 2,
    textState: "ExtractableText",
    text: "Chapter beta\npage three original",
  },
];

const draft = [{
  pageNumber1: 3,
  text: "Chapter beta\nDRAFT SEARCH TOKEN page three",
}];

const draftHit = searchProofreadPages(pages, draft, "search token");
assert.equal(draftHit.hits.length, 1);
assert.equal(draftHit.hits[0].pageNumber1, 3);
assert.equal(draftHit.hits[0].pageLabel, "1");
assert.equal(draftHit.hits[0].labelOccurrences, 2);
assert.equal(draftHit.hits[0].textSource, "draft");
assert.match(draftHit.hits[0].snippet, /DRAFT SEARCH TOKEN/);

const reverted = searchProofreadPages(pages, [], "search token");
assert.equal(reverted.hits.length, 0);
assert.equal(reverted.matchedPageCount, 0);
assert.deepEqual(reverted.nonExtractablePageNumbers, [2]);

const literal = searchProofreadPages(pages, [], "[X]");
assert.equal(literal.hits.length, 1);
assert.equal(literal.hits[0].pageNumber1, 1);
assert.equal(literal.hits[0].startIndex, 22);

const imageOnlyText = searchProofreadPages(pages, [], "ghost-only");
assert.equal(imageOnlyText.hits.length, 0);
assert.deepEqual(imageOnlyText.nonExtractablePageNumbers, [2]);

const acrossPages = searchProofreadPages(pages, [], "alpha beta");
assert.equal(acrossPages.hits.length, 0);

const bounded = searchProofreadPages(
  [{...pages[0], text: "hit hit hit"}],
  [],
  "hit",
  {maxResults: 2},
);
assert.equal(bounded.hits.length, 2);
assert.equal(bounded.displayedHitCount, 2);
assert.equal(bounded.totalHitCount, 3);
assert.equal(bounded.truncated, true);

const textareaCoordinates = searchProofreadPages(
  [{
    pageIndex0: 6,
    pageNumber1: 7,
    pageLabel: "1",
    labelOccurrences: 2,
    textState: "ExtractableText",
    text: "前😀 emoji\r\n第一行\r第二行 目标\r\n重复 目标",
  }],
  [],
  "目标",
);
const textareaText = normalizeProofreadTextForTextarea(
  "前😀 emoji\r\n第一行\r第二行 目标\r\n重复 目标",
);
assert.equal(textareaCoordinates.hits.length, 2);
assert.deepEqual(
  textareaCoordinates.hits.map((hit) => hit.startIndex),
  [
    textareaText.indexOf("目标"),
    textareaText.lastIndexOf("目标"),
  ],
);
assert.deepEqual(
  textareaCoordinates.hits.map((hit) =>
    resolveProofreadSearchHitSelection(
      textareaText,
      hit,
    )?.matchedText,
  ),
  ["目标", "目标"],
);
assert.equal(
  resolveProofreadSearchHitSelection(
    textareaText.replace("重复 目标", "重复 已改"),
    textareaCoordinates.hits[1],
  ),
  null,
);
assert.equal(
  resolveProofreadSearchHitSelection(
    "😀目标",
    {
      startIndex: 1,
      length: 2,
      matchedText: "目标",
    },
  ),
  null,
);

const pdfItems = [
  {
    str: "同一目标 ",
    hasEOL: false,
    transform: [1, 0, 0, 1, 10, 20],
    width: 60,
  },
  {
    str: "目标",
    hasEOL: true,
    transform: [1, 0, 0, 1, 80, 20],
    width: 40,
  },
  {
    str: "第二行目标",
    hasEOL: false,
    transform: [1, 0, 0, 1, 10, 40],
    width: 100,
  },
];
const pdfPageText = "同一目标 目标\n第二行目标";
const pdfCoordinateHits = searchProofreadPages(
  [{
    pageIndex0: 0,
    pageNumber1: 1,
    textState: "ExtractableText",
    text: pdfPageText,
  }],
  [],
  "目标",
);
const secondPdfCoordinate = mapPdfTextSearchHitToItems(
  pdfItems,
  pdfPageText,
  pdfCoordinateHits.hits[1],
);
assert.equal(secondPdfCoordinate.status, "mapped");
assert.deepEqual(
  secondPdfCoordinate.items,
  [
    {
      stringItemOrdinal: 1,
      startOffsetInItem: 0,
      endOffsetInItem: 2,
    },
  ],
);
assert.equal(
  mapPdfTextSearchHitToItems(
    pdfItems,
    "changed extraction",
    pdfCoordinateHits.hits[0],
  ).status,
  "text_mismatch",
);
assert.equal(
  mapPdfTextSearchHitToItems(
    [{str: "a\r\nb", hasEOL: false}],
    "a\nb",
    {
      startIndex: 2,
      length: 1,
      matchedText: "b",
    },
  ).status,
  "unsupported_line_breaks",
);

const uniqueLineOriginal =
  "Book title\nCafé 😀 target target\nTail";
const uniqueLineDraft =
  "A much longer changed title\nCafé 😀 target target\nTail";
const uniqueLineSameTerms = searchProofreadPages(
  [{
    pageIndex0: 0,
    pageNumber1: 1,
    textState: "ExtractableText",
    text: uniqueLineDraft,
  }],
  [{
    pageNumber1: 1,
    text: uniqueLineDraft,
  }],
  "target",
);
assert.equal(uniqueLineSameTerms.hits.length, 2);
const uniqueLineItems = [
  {str: "Book title", hasEOL: true},
  {str: "Café 😀 ", hasEOL: false},
  {str: "target target", hasEOL: true},
  {str: "Tail", hasEOL: false},
];
const uniqueLineMapped = mapPdfTextSearchHitToItemsUsingUniqueLine(
  uniqueLineItems,
  uniqueLineOriginal,
  uniqueLineDraft,
  uniqueLineSameTerms.hits[1],
);
assert.equal(uniqueLineMapped.status, "mapped");
assert.equal(uniqueLineMapped.uniqueWholeLine, true);
assert.equal(
  uniqueLineMapped.originalStartIndex,
  uniqueLineOriginal.lastIndexOf("target"),
);
assert.deepEqual(
  uniqueLineMapped.items,
  [{
    stringItemOrdinal: 2,
    startOffsetInItem: 7,
    endOffsetInItem: 13,
  }],
);

const normalizedOriginal =
  "First title\r\nStable emoji 😀 line\r\nTail";
const normalizedDraft =
  "Changed title\r\nStable emoji 😀 line\r\nTail";
const normalizedHit = searchProofreadPages(
  [{
    pageIndex0: 0,
    pageNumber1: 1,
    textState: "ExtractableText",
    text: normalizedDraft,
  }],
  [{
    pageNumber1: 1,
    text: normalizedDraft,
  }],
  "😀 line",
).hits[0];
const normalizedMapped = mapPdfTextSearchHitToItemsUsingUniqueLine(
  [
    {str: "First title", hasEOL: true},
    {str: "Stable emoji 😀 line", hasEOL: true},
    {str: "Tail", hasEOL: false},
  ],
  normalizedOriginal,
  normalizedDraft,
  normalizedHit,
);
assert.equal(normalizedMapped.status, "mapped");
assert.equal(normalizedMapped.uniqueWholeLine, true);

assert.equal(
  mapPdfTextSearchHitToItemsUsingUniqueLine(
    [
      {str: "same", hasEOL: true},
      {str: "same", hasEOL: false},
    ],
    "same\nsame",
    "same\nsame",
    {
      startIndex: 0,
      length: 4,
      matchedText: "same",
    },
  ).status,
  "ambiguous_current_line",
);
assert.equal(
  mapPdfTextSearchHitToItemsUsingUniqueLine(
    [
      {str: "same", hasEOL: true},
      {str: "same", hasEOL: false},
    ],
    "same\nsame",
    "prefix\nsame",
    {
      startIndex: 7,
      length: 4,
      matchedText: "same",
    },
  ).status,
  "ambiguous_original_line",
);
const missingCurrent = "changed heading\nmissing original line";
const missingHit = searchProofreadPages(
  [{
    pageIndex0: 0,
    pageNumber1: 1,
    textState: "ExtractableText",
    text: missingCurrent,
  }],
  [{
    pageNumber1: 1,
    text: missingCurrent,
  }],
  "original",
).hits[0];
assert.equal(
  mapPdfTextSearchHitToItemsUsingUniqueLine(
    [{str: "other page", hasEOL: false}],
    "other page",
    missingCurrent,
    missingHit,
  ).status,
  "missing_original_line",
);
assert.equal(
  mapPdfTextSearchHitToItemsUsingUniqueLine(
    [
      {str: "alpha beta", hasEOL: true},
      {str: "gamma", hasEOL: false},
    ],
    "alpha beta\ngamma",
    "alpha beta\ngamma",
    {
      startIndex: 6,
      length: 10,
      matchedText: "beta\ngamma",
    },
  ).status,
  "cross_line",
);

let fakeRangeStart = null;
let fakeRangeEnd = null;
const fakeDocument = {
  createRange() {
    return {
      setStart(node, offset) {
        fakeRangeStart = {node, offset};
      },
      setEnd(node, offset) {
        fakeRangeEnd = {node, offset};
      },
      getClientRects() {
        return [
          {left: 10, top: 20, right: 30, bottom: 32},
          {left: 990, top: 20, right: 1000, bottom: 32},
        ];
      },
      detach() {},
    };
  },
};
const textDivs = pdfItems.map((item) => ({
  firstChild: {textContent: item.str},
}));
const pdfRange = createPdfTextRangeForItems(
  textDivs,
  secondPdfCoordinate,
  fakeDocument,
);
assert.equal(fakeRangeStart.offset, 0);
assert.equal(fakeRangeEnd.offset, 2);
assert.deepEqual(
  collectPdfTextHighlightRects(
    pdfRange,
    {left: 0, top: 0, right: 200, bottom: 100},
  ),
  [{left: 10, top: 20, width: 20, height: 12}],
);

console.log(JSON.stringify({
  status: "Passed",
  draftOverridesExtractedText: true,
  draftRemovalRestoresExtractedText: true,
  literalRegexCharacters: true,
  nonExtractableTextIsNotSearched: true,
  pagesAreNotConcatenated: true,
  boundedResults: true,
  textareaLineEndingCoordinates: true,
  repeatedOccurrenceRange: true,
  matchedTextGuard: true,
  surrogateBoundaryRejected: true,
  pdfTextItemsMappedByCoordinate: true,
  pdfTextMismatchRejected: true,
  pdfCrLineBreaksRejected: true,
  uniqueWholeLineMapsUnchangedModifiedPageLine: true,
  uniqueWholeLineMapsSecondRepeatedSnippet: true,
  uniqueWholeLineNormalizesCrlfAndPreservesUtf16: true,
  duplicateCurrentOrOriginalLinesRejected: true,
  missingOriginalLineRejected: true,
  crossLineHitRejected: true,
  pdfRangeUsesRealTextNodes: true,
  offPageRangeRectsRejected: true,
}));
