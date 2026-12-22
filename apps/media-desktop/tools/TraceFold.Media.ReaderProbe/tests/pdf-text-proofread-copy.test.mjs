import assert from "node:assert/strict";
import { composeProofreadText } from "../web/proofread-copy.js";

const pages = [
  {
    pageIndex0: 2,
    pageNumber1: 3,
    pageLabel: "1",
    textState: "ExtractableText",
    text: "third extracted",
  },
  {
    pageIndex0: 1,
    pageNumber1: 2,
    pageLabel: "2",
    textState: "NoExtractableText",
    text: "must not be copied from an image-only page",
  },
  {
    pageIndex0: 0,
    pageNumber1: 1,
    pageLabel: "1",
    textState: "ExtractableText",
    text: "first extracted",
  },
  {
    pageIndex0: 3,
    pageNumber1: 4,
    pageLabel: "4",
    textState: "ExtractableText",
    text: "fourth extracted",
  },
];
const drafts = [
  {pageNumber1: 3, text: "third current draft"},
  {pageNumber1: 1, text: ""},
];

const composed = composeProofreadText(pages, drafts);
assert.equal(composed.text, "third current draft\n\nfourth extracted");
assert.equal(composed.pageCount, 2);
assert.doesNotMatch(composed.text, /物理第|页标签|image-only/);
assert.deepEqual(pages.map((page) => page.pageNumber1), [3, 2, 1, 4]);
assert.deepEqual(drafts, [
  {pageNumber1: 3, text: "third current draft"},
  {pageNumber1: 1, text: ""},
]);

assert.deepEqual(
  composeProofreadText(pages, [
    {pageNumber1: 1, text: "   "},
    {pageNumber1: 3, text: ""},
  ]),
  {text: "fourth extracted", pageCount: 1},
);
assert.deepEqual(
  composeProofreadText(pages, [
    {pageNumber1: 1, text: ""},
    {pageNumber1: 3, text: ""},
  ]),
  {text: "fourth extracted", pageCount: 1},
);
assert.deepEqual(
  composeProofreadText(
    pages.map((page) => page.textState === "ExtractableText"
      ? {...page, text: ""}
      : page),
    [],
  ),
  {text: "", pageCount: 0},
);
assert.throws(
  () => composeProofreadText([pages[0], pages[0]], []),
  /Duplicate physical page/,
);

console.log(JSON.stringify({
  status: "Passed",
  physicalOrder: [3, 4],
  draftOverride: true,
  activeEmptyDeletion: true,
  nonExtractableSkipped: true,
  labelsOmitted: true,
  duplicatePageRejected: true,
  inputUnchanged: true,
}));
