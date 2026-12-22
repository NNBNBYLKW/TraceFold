import assert from "node:assert/strict";
import {
  createPageDraftStore,
  listModifiedPages,
} from "../web/proofread-drafts.js";

const pages = [
  {
    pageNumber1: 1,
    pageLabel: null,
    labelOccurrences: 0,
    textState: "ExtractableText",
  },
  {
    pageNumber1: 2,
    pageLabel: "1",
    labelOccurrences: 2,
    textState: "NoExtractableText",
  },
  {
    pageNumber1: 3,
    pageLabel: "1",
    labelOccurrences: 2,
    textState: "ExtractableText",
  },
];
const drafts = createPageDraftStore();
drafts.save("modified-pages", 1, "原文为空但有修订", "");
drafts.save("modified-pages", 2, "图像页不能伪装成草稿", "");
drafts.save("modified-pages", 3, "", "原有文字");

let listed = listModifiedPages(
  pages,
  drafts.snapshot("modified-pages"),
);
assert.deepEqual(listed.map((page) => page.pageNumber1), [1, 3]);
assert.equal(listed[0].textState, "ExtractableText");
assert.equal(listed[1].pageLabel, "1");
assert.equal(listed[1].labelOccurrences, 2);

drafts.save("modified-pages", 1, "同页更新", "");
listed = listModifiedPages(
  pages,
  drafts.snapshot("modified-pages"),
);
assert.deepEqual(listed.map((page) => page.pageNumber1), [1, 3]);

drafts.save("modified-pages", 1, "", "");
listed = listModifiedPages(
  pages,
  drafts.snapshot("modified-pages"),
);
assert.deepEqual(listed.map((page) => page.pageNumber1), [3]);

assert.deepEqual(
  listModifiedPages([], drafts.snapshot("modified-pages")),
  [],
);

console.log(JSON.stringify({
  status: "Passed",
  emptyOriginalCorrectionListed: true,
  nonExtractablePageExcluded: true,
  deletionToEmptyListed: true,
  updatedPageNotDuplicated: true,
  revertedPageRemoved: true,
  physicalOrder: true,
  duplicateLabelRetainsPhysicalIdentity: true,
}));
