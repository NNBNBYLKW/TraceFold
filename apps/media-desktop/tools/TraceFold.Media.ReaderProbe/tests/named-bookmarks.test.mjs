import assert from "node:assert/strict";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import {
  BOOKMARK_STORAGE_KEY,
  MAX_BOOKMARKS,
  addNamedBookmark,
  filterBookmarks,
  parseBookmarkDocument,
  readBookmarkDocument,
  renameNamedBookmark,
  removeNamedBookmark,
} from "../web/bookmarks.js";

const here = path.dirname(fileURLToPath(import.meta.url));

class MemoryStorage {
  #values = new Map();

  getItem(key) {
    return this.#values.has(key) ? this.#values.get(key) : null;
  }

  setItem(key, value) {
    this.#values.set(key, String(value));
  }
}

const versionA = "a".repeat(64);
const versionA2 = "b".repeat(64);
const versionB = "c".repeat(64);
function assertErrorCode(fn, code) {
  assert.throws(fn, (error) => error?.code === code);
}
const p001 = {
  format: "epub",
  readium: {
    href: "chapter01.xhtml",
    locations: { fragments: ["p001"], position: 1, progression: 0 },
  },
};
const storage = new MemoryStorage();

const saved = addNamedBookmark(storage, {
  id: "bookmark-0001",
  name: "Chapter current",
  contentId: "nested",
  version: versionA,
  locator: p001,
  locatorSummary: "EPUB chapter01.xhtml; first reported locator p001",
  createdAtUtc: "2026-11-25T21:00:00.000Z",
});
assert.equal(saved.locator.readium.locations.position, 1);
assert.equal(saved.locator.readium.locations.fragments[0], "p001");

// A separately confirmed TOC anchor p003 does not replace reader.locator() p001.
assert.notEqual(saved.locator.readium.locations.fragments[0], "p003");
assert.equal(filterBookmarks(readBookmarkDocument(storage).bookmarks, "nested", versionA).length, 1);

addNamedBookmark(storage, {
  id: "bookmark-0002",
  name: "Chapter current",
  contentId: "nested",
  version: versionA2,
  locator: {
    format: "pdf",
    pageIndex0: 2,
    pageNumber1: 3,
    zoom: 1,
    rotation: 0,
  },
  locatorSummary: "PDF pageIndex0=2",
  createdAtUtc: "2026-11-25T21:01:00.000Z",
});
addNamedBookmark(storage, {
  id: "bookmark-0003",
  name: "Chapter current",
  contentId: "horizontal",
  version: versionB,
  locator: p001,
  locatorSummary: "EPUB chapter01.xhtml",
  createdAtUtc: "2026-11-25T21:02:00.000Z",
});

assert.equal(filterBookmarks(readBookmarkDocument(storage).bookmarks, "nested", versionA).length, 1);
assert.equal(filterBookmarks(readBookmarkDocument(storage).bookmarks, "nested", versionA2).length, 1);
assert.equal(filterBookmarks(readBookmarkDocument(storage).bookmarks, "horizontal", versionB).length, 1);

const beforeRename = readBookmarkDocument(storage).bookmarks;
const renamed = renameNamedBookmark(
  storage,
  "nested",
  versionA,
  "bookmark-0001",
  "  Renamed chapter  ",
);
const afterRename = readBookmarkDocument(storage).bookmarks;
assert.equal(renamed.id, "bookmark-0001");
assert.equal(renamed.name, "Renamed chapter");
assert.deepEqual(renamed.locator, beforeRename[0].locator);
assert.equal(renamed.locatorSummary, beforeRename[0].locatorSummary);
assert.equal(renamed.createdAtUtc, beforeRename[0].createdAtUtc);
assert.equal(renamed.version, beforeRename[0].version);
assert.deepEqual(
  afterRename.map((bookmark) => bookmark.id),
  beforeRename.map((bookmark) => bookmark.id),
);
assert.equal(afterRename[0].name, "Renamed chapter");
assertErrorCode(
  () => renameNamedBookmark(
    storage,
    "nested",
    versionA2,
    "bookmark-0001",
    "Wrong version",
  ),
  "bookmark_not_found",
);

const renameDuplicateStorage = new MemoryStorage();
addNamedBookmark(renameDuplicateStorage, {
  id: "bookmark-duplicate-a",
  name: "First",
  contentId: "nested",
  version: versionA,
  locator: p001,
  locatorSummary: "EPUB chapter01.xhtml",
  createdAtUtc: "2026-11-25T21:00:00.000Z",
});
addNamedBookmark(renameDuplicateStorage, {
  id: "bookmark-duplicate-b",
  name: "Second",
  contentId: "nested",
  version: versionA,
  locator: p001,
  locatorSummary: "EPUB chapter01.xhtml",
  createdAtUtc: "2026-11-25T21:01:00.000Z",
});
const duplicateBefore = renameDuplicateStorage.getItem(BOOKMARK_STORAGE_KEY);
assertErrorCode(
  () => renameNamedBookmark(
    renameDuplicateStorage,
    "nested",
    versionA,
    "bookmark-duplicate-a",
    " second ",
  ),
  "bookmark_name_duplicate",
);
assert.equal(
  renameDuplicateStorage.getItem(BOOKMARK_STORAGE_KEY),
  duplicateBefore,
);

assertErrorCode(
  () => addNamedBookmark(storage, {
    name: " renamed CHAPTER ",
    contentId: "nested",
    version: versionA,
    locator: p001,
    locatorSummary: "duplicate",
  }),
  "bookmark_name_duplicate",
);

assertErrorCode(
  () => removeNamedBookmark(storage, "nested", versionA, "bookmark-0002"),
  "bookmark_not_found",
);
const removed = removeNamedBookmark(storage, "nested", versionA, "bookmark-0001");
assert.equal(removed.name, "Renamed chapter");
assert.equal(filterBookmarks(readBookmarkDocument(storage).bookmarks, "nested", versionA).length, 0);
assert.equal(filterBookmarks(readBookmarkDocument(storage).bookmarks, "nested", versionA2).length, 1);

assertErrorCode(
  () => addNamedBookmark(storage, {
    name: "\n",
    contentId: "nested",
    version: versionA,
    locator: p001,
    locatorSummary: "bad name",
  }),
  "bookmark_name_invalid",
);
assertErrorCode(
  () => addNamedBookmark(storage, {
    name: "Too large",
    contentId: "nested",
    version: versionA,
    locator: { format: "pdf", value: "x".repeat(40 * 1024) },
    locatorSummary: "too large",
  }),
  "bookmark_locator_invalid",
);

const malformed = new MemoryStorage();
malformed.setItem(BOOKMARK_STORAGE_KEY, "{\"schema\":\"wrong\"}");
assertErrorCode(() => readBookmarkDocument(malformed), "bookmark_storage_invalid");

const failing = new MemoryStorage();
failing.setItem(BOOKMARK_STORAGE_KEY, JSON.stringify({
  schema: "tracefold.readerprobe.named-bookmarks",
  schemaVersion: 1,
  bookmarks: [],
}));
const original = failing.getItem(BOOKMARK_STORAGE_KEY);
const failingStorage = {
  getItem: (key) => failing.getItem(key),
  setItem: () => {
    throw new Error("quota");
  },
};
assertErrorCode(
  () => addNamedBookmark(failingStorage, {
    name: "Quota",
    contentId: "nested",
    version: versionA,
    locator: p001,
    locatorSummary: "quota",
  }),
  "bookmark_storage_unavailable",
);
assert.equal(failing.getItem(BOOKMARK_STORAGE_KEY), original);

const renameFailure = new MemoryStorage();
addNamedBookmark(renameFailure, {
  id: "bookmark-failure",
  name: "Original",
  contentId: "nested",
  version: versionA,
  locator: p001,
  locatorSummary: "EPUB chapter01.xhtml",
  createdAtUtc: "2026-11-25T21:00:00.000Z",
});
const renameOriginal = renameFailure.getItem(BOOKMARK_STORAGE_KEY);
const renameFailingStorage = {
  getItem: (key) => renameFailure.getItem(key),
  setItem: () => {
    throw new Error("quota");
  },
};
assertErrorCode(
  () => renameNamedBookmark(
    renameFailingStorage,
    "nested",
    versionA,
    "bookmark-failure",
    "Changed",
  ),
  "bookmark_storage_unavailable",
);
assert.equal(renameFailure.getItem(BOOKMARK_STORAGE_KEY), renameOriginal);

const full = new MemoryStorage();
full.setItem(BOOKMARK_STORAGE_KEY, JSON.stringify({
  schema: "tracefold.readerprobe.named-bookmarks",
  schemaVersion: 1,
  bookmarks: Array.from({ length: MAX_BOOKMARKS }, (_, index) => ({
    id: `bookmark-${String(index).padStart(4, "0")}`,
    name: `Bookmark ${index}`,
    contentId: `fixture-${index}`,
    version: versionA,
    locator: p001,
    locatorSummary: "EPUB chapter01.xhtml",
    createdAtUtc: "2026-11-25T21:00:00.000Z",
  })),
}));
assertErrorCode(
  () => addNamedBookmark(full, {
    name: "Overflow",
    contentId: "nested",
    version: versionA,
    locator: p001,
    locatorSummary: "overflow",
  }),
  "bookmark_limit_reached",
);

const probeSource = await fs.readFile(path.join(here, "../web/probe.js"), "utf8");
const htmlSource = await fs.readFile(path.join(here, "../web/index.html"), "utf8");
for (const id of [
  "bookmark-name",
  "bookmark-add",
  "bookmark-list",
  "bookmark-restore",
  "bookmark-rename-name",
  "bookmark-rename",
  "bookmark-remove",
  "bookmark-reload-shell",
]) {
  assert.match(htmlSource, new RegExp(`id="${id}"`));
}
assert.match(probeSource, /reader\.locator\(\)/);
assert.match(htmlSource, /Bookmark current first reported locator/);
assert.match(probeSource, /current first reported locator/);
assert.match(probeSource, /not the last TOC request/);
assert.match(probeSource, /readerGeneration/);
assert.match(probeSource, /active\.goWithEvidence/);
assert.match(probeSource, /requestAccepted:navigation\.requestAccepted/);
assert.match(probeSource, /observation:navigation\.observation/);
assert.match(probeSource, /renameNamedBookmark/);
assert.match(probeSource, /NamedBookmarkRenamed/);

console.log(JSON.stringify({
  status: "Passed",
  storageKey: BOOKMARK_STORAGE_KEY,
  maxBookmarks: MAX_BOOKMARKS,
  fixtureIdentityAndVersionFiltering: true,
  currentReportedLocatorNotRequestedAnchor: true,
  sameStorageReloadRetained: true,
  renameKeepsIdentityLocatorAndOrder: true,
  renameFailurePreservesPriorValue: true,
  duplicateAndStaleOperationsRejected: true,
  malformedStorageRejected: true,
  failedWritePreservedPriorValue: true,
  staticUiWiringPresent: true,
}));
