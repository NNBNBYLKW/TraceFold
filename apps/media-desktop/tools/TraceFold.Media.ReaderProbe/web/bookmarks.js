export const BOOKMARK_STORAGE_KEY = "tracefold.readerprobe.named-bookmarks.v1";
export const BOOKMARK_SCHEMA = "tracefold.readerprobe.named-bookmarks";
export const BOOKMARK_SCHEMA_VERSION = 1;
export const MAX_BOOKMARKS = 100;
export const MAX_BOOKMARK_NAME_LENGTH = 80;
export const MAX_LOCATOR_JSON_BYTES = 32 * 1024;

function errorWithCode(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

function requireIdentity(contentId, version) {
  if (typeof contentId !== "string" || contentId.length === 0 || contentId.length > 200) {
    throw errorWithCode("bookmark_content_invalid", "Bookmark fixture identity is invalid.");
  }
  if (typeof version !== "string" || !/^[0-9a-f]{64}$/i.test(version)) {
    throw errorWithCode("bookmark_version_invalid", "Bookmark fixture version is invalid.");
  }
}

function normalizedName(value) {
  if (typeof value !== "string") {
    throw errorWithCode("bookmark_name_invalid", "Bookmark name is required.");
  }
  const name = value.trim();
  if (
    name.length === 0
    || name.length > MAX_BOOKMARK_NAME_LENGTH
    || /[\u0000-\u001f\u007f]/.test(name)
  ) {
    throw errorWithCode(
      "bookmark_name_invalid",
      `Bookmark name must be 1-${MAX_BOOKMARK_NAME_LENGTH} printable characters.`,
    );
  }
  return name;
}

function validateLocator(locator) {
  if (!locator || typeof locator !== "object" || Array.isArray(locator)) {
    throw errorWithCode("bookmark_locator_invalid", "Bookmark locator must be an object.");
  }
  if (locator.format !== "pdf" && locator.format !== "epub") {
    throw errorWithCode("bookmark_locator_invalid", "Bookmark locator must be PDF or EPUB.");
  }
  let serialized;
  try {
    serialized = JSON.stringify(locator);
  } catch {
    throw errorWithCode("bookmark_locator_invalid", "Bookmark locator is not serializable.");
  }
  if (new TextEncoder().encode(serialized).byteLength > MAX_LOCATOR_JSON_BYTES) {
    throw errorWithCode("bookmark_locator_invalid", "Bookmark locator exceeds the local limit.");
  }
  return structuredClone(locator);
}

function validateBookmark(bookmark) {
  if (
    !bookmark
    || typeof bookmark !== "object"
    || typeof bookmark.id !== "string"
    || !/^[A-Za-z0-9-]{8,100}$/.test(bookmark.id)
    || typeof bookmark.name !== "string"
    || typeof bookmark.createdAtUtc !== "string"
    || typeof bookmark.locatorSummary !== "string"
  ) {
    throw errorWithCode("bookmark_storage_invalid", "Stored bookmark record is invalid.");
  }
  normalizedName(bookmark.name);
  requireIdentity(bookmark.contentId, bookmark.version);
  validateLocator(bookmark.locator);
  if (!Number.isFinite(Date.parse(bookmark.createdAtUtc))) {
    throw errorWithCode("bookmark_storage_invalid", "Stored bookmark timestamp is invalid.");
  }
  if (bookmark.locatorSummary.length === 0 || bookmark.locatorSummary.length > 1000) {
    throw errorWithCode("bookmark_storage_invalid", "Stored bookmark summary is invalid.");
  }
  return bookmark;
}

function emptyDocument() {
  return {
    schema: BOOKMARK_SCHEMA,
    schemaVersion: BOOKMARK_SCHEMA_VERSION,
    bookmarks: [],
  };
}

export function parseBookmarkDocument(raw) {
  if (raw === null || raw === undefined || raw === "") {
    return emptyDocument();
  }
  let document;
  try {
    document = JSON.parse(raw);
  } catch {
    throw errorWithCode("bookmark_storage_invalid", "Stored bookmark JSON is invalid.");
  }
  if (
    !document
    || document.schema !== BOOKMARK_SCHEMA
    || document.schemaVersion !== BOOKMARK_SCHEMA_VERSION
    || !Array.isArray(document.bookmarks)
    || document.bookmarks.length > MAX_BOOKMARKS
  ) {
    throw errorWithCode("bookmark_storage_invalid", "Stored bookmark document is invalid.");
  }
  document.bookmarks.forEach(validateBookmark);
  return {
    schema: BOOKMARK_SCHEMA,
    schemaVersion: BOOKMARK_SCHEMA_VERSION,
    bookmarks: document.bookmarks,
  };
}

function writeDocument(storage, document) {
  if (!storage || typeof storage.getItem !== "function" || typeof storage.setItem !== "function") {
    throw errorWithCode("bookmark_storage_unavailable", "Local bookmark storage is unavailable.");
  }
  try {
    storage.setItem(BOOKMARK_STORAGE_KEY, JSON.stringify(document));
  } catch (cause) {
    throw errorWithCode("bookmark_storage_unavailable", "Local bookmark storage could not be written.", cause);
  }
}

export function readBookmarkDocument(storage) {
  if (!storage || typeof storage.getItem !== "function") {
    throw errorWithCode("bookmark_storage_unavailable", "Local bookmark storage is unavailable.");
  }
  try {
    return parseBookmarkDocument(storage.getItem(BOOKMARK_STORAGE_KEY));
  } catch (cause) {
    if (cause?.code === "bookmark_storage_invalid") throw cause;
    throw errorWithCode("bookmark_storage_unavailable", "Local bookmark storage could not be read.", cause);
  }
}

export function filterBookmarks(bookmarks, contentId, version) {
  requireIdentity(contentId, version);
  return bookmarks.filter((bookmark) =>
    bookmark.contentId === contentId && bookmark.version === version);
}

export function addNamedBookmark(storage, input) {
  requireIdentity(input?.contentId, input?.version);
  const name = normalizedName(input?.name);
  const locator = validateLocator(input?.locator);
  const locatorSummary = typeof input?.locatorSummary === "string"
    ? input.locatorSummary.trim()
    : "";
  if (locatorSummary.length === 0 || locatorSummary.length > 1000) {
    throw errorWithCode("bookmark_summary_invalid", "Bookmark locator summary is invalid.");
  }

  const document = readBookmarkDocument(storage);
  const duplicate = document.bookmarks.some((bookmark) =>
    bookmark.contentId === input.contentId
    && bookmark.version === input.version
    && bookmark.name.localeCompare(name, undefined, { sensitivity: "accent" }) === 0);
  if (duplicate) {
    throw errorWithCode("bookmark_name_duplicate", "A bookmark with this name already exists for the selected fixture version.");
  }

  const id = typeof input.id === "string" ? input.id : globalThis.crypto.randomUUID();
  if (!/^[A-Za-z0-9-]{8,100}$/.test(id)) {
    throw errorWithCode("bookmark_id_invalid", "Bookmark identity is invalid.");
  }
  const createdAtUtc = typeof input.createdAtUtc === "string"
    ? input.createdAtUtc
    : new Date().toISOString();
  if (!Number.isFinite(Date.parse(createdAtUtc))) {
    throw errorWithCode("bookmark_timestamp_invalid", "Bookmark timestamp is invalid.");
  }

  const bookmark = {
    id,
    name,
    contentId: input.contentId,
    version: input.version.toLowerCase(),
    locator,
    locatorSummary,
    createdAtUtc,
  };
  const next = {
    schema: BOOKMARK_SCHEMA,
    schemaVersion: BOOKMARK_SCHEMA_VERSION,
    bookmarks: [...document.bookmarks, bookmark],
  };
  if (next.bookmarks.length > MAX_BOOKMARKS) {
    throw errorWithCode("bookmark_limit_reached", `At most ${MAX_BOOKMARKS} bookmarks are supported.`);
  }
  writeDocument(storage, next);
  return structuredClone(bookmark);
}

export function removeNamedBookmark(storage, contentId, version, bookmarkId) {
  requireIdentity(contentId, version);
  const document = readBookmarkDocument(storage);
  const index = document.bookmarks.findIndex((bookmark) =>
    bookmark.id === bookmarkId
    && bookmark.contentId === contentId
    && bookmark.version.toLowerCase() === version.toLowerCase());
  if (index < 0) {
    throw errorWithCode("bookmark_not_found", "The selected bookmark is stale or belongs to another fixture.");
  }
  const removed = document.bookmarks[index];
  const next = {
    schema: BOOKMARK_SCHEMA,
    schemaVersion: BOOKMARK_SCHEMA_VERSION,
    bookmarks: document.bookmarks.filter((_, current) => current !== index),
  };
  writeDocument(storage, next);
  return structuredClone(removed);
}

export function renameNamedBookmark(
  storage,
  contentId,
  version,
  bookmarkId,
  value,
) {
  requireIdentity(contentId, version);
  const name = normalizedName(value);
  const document = readBookmarkDocument(storage);
  const index = document.bookmarks.findIndex((bookmark) =>
    bookmark.id === bookmarkId
    && bookmark.contentId === contentId
    && bookmark.version.toLowerCase() === version.toLowerCase());
  if (index < 0) {
    throw errorWithCode(
      "bookmark_not_found",
      "The selected bookmark is stale or belongs to another fixture.",
    );
  }
  const current = document.bookmarks[index];
  const duplicate = document.bookmarks.some((bookmark, candidate) =>
    candidate !== index
    && bookmark.contentId === contentId
    && bookmark.version.toLowerCase() === version.toLowerCase()
    && bookmark.name.localeCompare(name, undefined, {
      sensitivity: "accent",
    }) === 0);
  if (duplicate) {
    throw errorWithCode(
      "bookmark_name_duplicate",
      "A bookmark with this name already exists for the selected fixture version.",
    );
  }
  const renamed = {...current, name};
  if (name === current.name) {
    return structuredClone(renamed);
  }
  const bookmarks = [...document.bookmarks];
  bookmarks[index] = renamed;
  writeDocument(storage, {
    schema: BOOKMARK_SCHEMA,
    schemaVersion: BOOKMARK_SCHEMA_VERSION,
    bookmarks,
  });
  return structuredClone(renamed);
}
