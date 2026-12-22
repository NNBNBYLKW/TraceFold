#!/usr/bin/env node

import { createHash, randomUUID } from "node:crypto";
import { createReadStream, promises as fs } from "node:fs";
import http from "node:http";
import path from "node:path";
import { spawn } from "node:child_process";
import { fileURLToPath } from "node:url";
import { isDeepStrictEqual } from "node:util";
import {
  buildCorrectionTemplate,
  locatePhysicalPage,
  proofreadExtractedText,
} from "./PdfTextProofread.mjs";
import {
  extractPdfText,
  writeExclusiveText,
} from "./PdfTextExtract.mjs";
import { createPageRequestGate } from "./web/proofread-state.js";
import { searchProofreadPages } from "./web/proofread-search.js";

const here = path.dirname(fileURLToPath(import.meta.url));
const repositoryRoot = path.resolve(here, "../../../..");
const MAX_PDF_BYTES = 256 * 1024 * 1024;
const MAX_EXTRACTION_BYTES = 64 * 1024 * 1024;
const MAX_REQUEST_BYTES = 16 * 1024 * 1024;
const MAX_STATIC_BYTES = 64 * 1024 * 1024;
const MAX_RESULT_BYTES = 64 * 1024 * 1024;
const mimeByExtension = new Map([
  [".html", "text/html; charset=utf-8"],
  [".css", "text/css; charset=utf-8"],
  [".js", "text/javascript; charset=utf-8"],
  [".mjs", "text/javascript; charset=utf-8"],
  [".json", "application/json; charset=utf-8"],
  [".wasm", "application/wasm"],
  [".bcmap", "application/octet-stream"],
  [".pfb", "application/octet-stream"],
  [".ttf", "font/ttf"],
  [".afm", "text/plain; charset=utf-8"],
  [".bin", "application/octet-stream"],
]);

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function errorWithCode(code, message) {
  const error = new Error(message);
  error.code = code;
  return error;
}

function requirePathInside(root, relative) {
  const resolved = path.resolve(root, relative);
  const prefix = root.endsWith(path.sep) ? root : root + path.sep;
  if (resolved !== root && !resolved.startsWith(prefix)) {
    throw errorWithCode("path_escape", "The requested path leaves the allowed root.");
  }
  return resolved;
}

function parseArgs(argv) {
  const values = new Map();
  const flags = new Set(["--verify-only", "--open", "--help"]);
  const allowed = new Set([
    "--repository-root",
    "--pdfjs-root",
    "--ui-root",
    "--samples",
    "--results",
    "--port",
  ]);
  for (let index = 0; index < argv.length; index += 1) {
    const name = argv[index];
    if (flags.has(name)) {
      values.set(name, true);
      continue;
    }
    if (!allowed.has(name)) {
      throw errorWithCode("argument_unknown", `Unknown argument: ${name}`);
    }
    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) {
      throw errorWithCode("argument_value_missing", `Missing value for ${name}.`);
    }
    values.set(name, value);
    index += 1;
  }
  return {
    help: values.has("--help"),
    verifyOnly: values.has("--verify-only"),
    open: values.has("--open"),
    repositoryRoot: path.resolve(values.get("--repository-root") ?? repositoryRoot),
    pdfjsRoot: path.resolve(
      values.get("--pdfjs-root")
        ?? path.join(repositoryRoot, ".cache", "reader-p1", "packages", "pdfjs-dist"),
    ),
    uiRoot: path.resolve(values.get("--ui-root") ?? path.join(here, "web")),
    samples: values.get("--samples") ? path.resolve(values.get("--samples")) : null,
    results: path.resolve(
      values.get("--results")
        ?? path.join(repositoryRoot, ".cache", "tmp", "pdf-text-proofread-ui-results"),
    ),
    port: Number(values.get("--port") ?? 0),
  };
}

function usage() {
  return [
    "Usage:",
    "  node PdfTextProofreadUiServer.mjs --samples <directory> [--results <directory>] [--open]",
    "  node PdfTextProofreadUiServer.mjs --verify-only --samples <directory> --results <new-directory>",
    "",
    "The server binds only 127.0.0.1. The browser must explicitly select the PDF",
    "and extraction JSON. The server writes copies and the new proofread result",
    "only below --results; source files are never modified.",
  ].join("\n");
}

function sendJson(response, status, value) {
  const bytes = Buffer.from(`${JSON.stringify(value)}\n`, "utf8");
  response.writeHead(status, {
    "Content-Type": "application/json; charset=utf-8",
    "Content-Length": bytes.length,
    "Cache-Control": "no-store",
  });
  response.end(bytes);
}

function sendError(response, status, code, message) {
  sendJson(response, status, { status: "error", code, message });
}

function readBody(request, limit) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    request.on("data", (chunk) => {
      size += chunk.length;
      if (size > limit) {
        reject(errorWithCode("request_too_large", "The request body exceeds the local limit."));
        request.destroy();
        return;
      }
      chunks.push(chunk);
    });
    request.on("end", () => resolve(Buffer.concat(chunks, size)));
    request.on("error", reject);
  });
}

function normalizePages(document, {
  requireExtractionShape = true,
  shapeCode = "extraction_shape_invalid",
  shapeMessage = "The extracted PDF text document is invalid.",
  identityCode = "extraction_page_identity_invalid",
  digestCode = "extraction_page_digest_invalid",
} = {}) {
  if (
    document?.schemaVersion !== 1
    || !Array.isArray(document.pages)
    || document.pages.length === 0
    || document.summary?.pages !== document.pages.length
    || (
      requireExtractionShape
      && (
        document.status !== "Passed"
        || !Number.isInteger(document.input?.bytes)
        || typeof document.input?.sha256 !== "string"
      )
    )
  ) {
    throw errorWithCode(shapeCode, shapeMessage);
  }
  for (let index = 0; index < document.pages.length; index += 1) {
    const page = document.pages[index];
    if (
      page.pageIndex0 !== index
      || page.pageNumber1 !== index + 1
      || typeof page.text !== "string"
      || page.locator?.pageIndex0 !== index
      || page.locator?.pageNumber1 !== index + 1
    ) {
      throw errorWithCode(
        identityCode,
        `Page ${index} is not a contiguous physical page record.`,
      );
    }
    const expectedTextSha256 = sha256(Buffer.from(page.text, "utf8"));
    if (
      typeof page.textSha256 !== "string"
      || page.textSha256.toLowerCase() !== expectedTextSha256
      || page.contentId !== `sha256:${page.textSha256}`
    ) {
      throw errorWithCode(
        digestCode,
        `Page ${index} has an invalid text digest.`,
      );
    }
  }
}

function pageProjection(page) {
  return {
    pageIndex0: page.pageIndex0,
    pageNumber1: page.pageNumber1,
    pageLabel: page.pageLabel ?? null,
    labelOccurrences: page.labelOccurrences ?? null,
    labelIsUnique: page.labelIsUnique ?? null,
    textState: page.textState,
    textItems: page.textItems ?? null,
    lineCount: page.lineCount ?? null,
    textBytes: Buffer.byteLength(page.text, "utf8"),
    textSha256: page.textSha256,
  };
}

function textPreview(value) {
  return value.length <= 240 ? value : `${value.slice(0, 240)}…`;
}

function isDigest(value) {
  return typeof value === "string" && /^[0-9a-f]{64}$/i.test(value);
}

export function validatePriorProofreadResult(loaded, result) {
  if (
    result?.schemaVersion !== 1
    || result.schema !== "tracefold.pdf-text-proofread.result"
    || result.status !== "Passed"
    || !Number.isSafeInteger(result.source?.pdf?.bytes)
    || !isDigest(result.source?.pdf?.sha256)
    || !Number.isSafeInteger(result.source?.extraction?.bytes)
    || !isDigest(result.source?.extraction?.sha256)
    || !Number.isSafeInteger(result.source?.corrections?.bytes)
    || result.source.corrections.bytes < 1
    || !isDigest(result.source?.corrections?.sha256)
    || !Array.isArray(result.corrections)
  ) {
    throw errorWithCode(
      "prior_result_shape_invalid",
      "The prior proofread result does not match the existing result contract.",
    );
  }
  if (
    result.source.pdf.bytes !== loaded.pdfBytes.length
    || result.source.pdf.sha256.toLowerCase() !== loaded.pdfSha256.toLowerCase()
  ) {
    throw errorWithCode(
      "pdf_identity_mismatch",
      "The prior result targets a different PDF byte identity.",
    );
  }
  if (
    result.source.extraction.bytes !== loaded.extractionBytes.length
    || result.source.extraction.sha256.toLowerCase()
      !== loaded.extractionSha256.toLowerCase()
  ) {
    throw errorWithCode(
      "extraction_identity_mismatch",
      "The prior result targets a different extracted-text document.",
    );
  }
  normalizePages(result, {
    requireExtractionShape: false,
    shapeCode: "prior_result_shape_invalid",
    shapeMessage: "The prior proofread result has an invalid physical page set.",
    identityCode: "prior_result_page_identity_invalid",
    digestCode: "prior_result_page_digest_invalid",
  });
  if (result.pages.length !== loaded.extraction.pages.length) {
    throw errorWithCode(
      "prior_result_page_set_invalid",
      "The prior result does not contain the complete physical page set.",
    );
  }

  const seen = new Set();
  const correctedPages = [];
  for (const correction of result.corrections) {
    if (
      !Number.isInteger(correction?.pageNumber1)
      || correction.pageNumber1 < 1
      || typeof correction.originalTextSha256 !== "string"
      || typeof correction.correctedTextSha256 !== "string"
      || typeof correction.correctedTextPreview !== "string"
    ) {
      throw errorWithCode(
        "prior_result_correction_invalid",
        "A prior-result correction record is invalid.",
      );
    }
    if (seen.has(correction.pageNumber1)) {
      throw errorWithCode(
        "correction_page_duplicate",
        "The prior result corrects a physical page more than once.",
      );
    }
    seen.add(correction.pageNumber1);
    const extractionPage = locatePhysicalPage(
      loaded.extraction,
      correction.pageNumber1,
    );
    const resultPage = locatePhysicalPage(result, correction.pageNumber1);
    if (extractionPage.textState !== "ExtractableText") {
      throw errorWithCode(
        "page_not_extractable",
        `Physical page ${correction.pageNumber1} has no extractable text; OCR is not run.`,
      );
    }
    if (
      correction.originalTextSha256.toLowerCase()
        !== extractionPage.textSha256.toLowerCase()
      || correction.correctedTextSha256.toLowerCase()
        !== resultPage.textSha256.toLowerCase()
      || correction.correctedTextPreview !== textPreview(resultPage.text)
    ) {
      throw errorWithCode(
        "prior_result_correction_inconsistent",
        `Physical page ${correction.pageNumber1} has inconsistent correction facts.`,
      );
    }
    correctedPages.push({
      pageNumber1: extractionPage.pageNumber1,
      expectedTextSha256: extractionPage.textSha256,
      text: resultPage.text,
    });
  }
  if (correctedPages.length === 0) {
    throw errorWithCode(
      "prior_result_correction_invalid",
      "The prior result contains no correction record.",
    );
  }
  correctedPages.sort((left, right) => left.pageNumber1 - right.pageNumber1);

  const derivedCorrections = {
    schema: "tracefold.pdf-text-proofread.corrections",
    schemaVersion: 1,
    pdf: {
      bytes: loaded.pdfBytes.length,
      sha256: loaded.pdfSha256,
    },
    extraction: {
      bytes: loaded.extractionBytes.length,
      sha256: loaded.extractionSha256,
    },
    pages: correctedPages,
  };
  const derivedCorrectionsBytes = Buffer.from(
    `${JSON.stringify(derivedCorrections, null, 2)}\n`,
    "utf8",
  );
  const recomputed = proofreadExtractedText(
    loaded.extraction,
    derivedCorrections,
    {
      pdf: derivedCorrections.pdf,
      extraction: derivedCorrections.extraction,
      corrections: {
        bytes: derivedCorrectionsBytes.length,
        sha256: sha256(derivedCorrectionsBytes),
      },
    },
  );
  if (
    !isDeepStrictEqual(result.extractor, recomputed.extractor)
    || !isDeepStrictEqual(result.pageLabels, recomputed.pageLabels)
    || !isDeepStrictEqual(result.pages, recomputed.pages)
    || !isDeepStrictEqual(result.corrections, recomputed.corrections)
    || !isDeepStrictEqual(result.summary, recomputed.summary)
  ) {
    throw errorWithCode(
      "prior_result_inconsistent",
      "The prior result pages or correction facts do not reproduce from the selected sources.",
    );
  }

  const importedDrafts = recomputed.pages
    .filter((page, index) =>
      page.textState === "ExtractableText"
      && page.text !== loaded.extraction.pages[index].text)
    .map((page) => ({
      pageNumber1: page.pageNumber1,
      text: page.text,
    }));
  const noOpPageNumbers = recomputed.corrections
    .filter((page) =>
      page.correctedTextSha256.toLowerCase()
      === page.originalTextSha256.toLowerCase())
    .map((page) => page.pageNumber1);
  return {
    status: "imported",
    sessionId: loaded.sessionId,
    pdfSha256: loaded.pdfSha256,
    extractionSha256: loaded.extractionSha256,
    importedDrafts,
    appliedPageNumbers: recomputed.corrections.map((page) => page.pageNumber1),
    noOpPageNumbers,
    rawCorrectionsBytesVerified: false,
    limitation:
      "The original corrections file bytes were not supplied; only the selected PDF, extraction, and prior result were validated.",
  };
}

async function writeFreshFile(filePath, bytes) {
  const parent = path.dirname(filePath);
  await fs.mkdir(parent, { recursive: true });
  let handle;
  try {
    handle = await fs.open(filePath, "wx", 0o600);
    await handle.writeFile(bytes);
    await handle.sync();
  } catch (error) {
    if (error.code === "EEXIST") {
      throw errorWithCode("output_exists", "Refusing to overwrite an existing file.");
    }
    throw error;
  } finally {
    if (handle) await handle.close().catch(() => {});
  }
}

async function readSessionFile(filePath, maximumBytes) {
  const stat = await fs.stat(filePath);
  if (!stat.isFile() || stat.size <= 0 || stat.size > maximumBytes) {
    throw errorWithCode("input_size_invalid", "A selected source file is outside the local limit.");
  }
  return fs.readFile(filePath);
}

export async function loadSessionFiles(session, hashBytes = sha256) {
  if (!session.pdfPath || !session.extractionPath) {
    throw errorWithCode("session_incomplete", "Select both the PDF and extraction JSON first.");
  }
  const [pdfBytes, extractionBytes] = await Promise.all([
    readSessionFile(session.pdfPath, MAX_PDF_BYTES),
    readSessionFile(session.extractionPath, MAX_EXTRACTION_BYTES),
  ]);
  let extraction;
  try {
    extraction = JSON.parse(extractionBytes.toString("utf8"));
  } catch {
    throw errorWithCode("json_invalid", "The extraction JSON is not valid JSON.");
  }
  normalizePages(extraction);
  const pdfSha256 = hashBytes(pdfBytes);
  const extractionSha256 = hashBytes(extractionBytes);
  if (
    extraction.input.bytes !== pdfBytes.length
    || extraction.input.sha256.toLowerCase() !== pdfSha256
  ) {
    throw errorWithCode(
      "pdf_identity_mismatch",
      "The extracted text does not belong to the selected PDF.",
    );
  }
  return {
    pdfBytes,
    extractionBytes,
    extraction,
    pdfSha256,
    extractionSha256,
  };
}

async function ensureLoaded(session) {
  if (!session.loaded) {
    session.loaded = {
      ...await loadSessionFiles(session),
      sessionId: session.id,
    };
  }
  return session.loaded;
}

async function ensurePdfTextExtraction(session, options) {
  if (session.extractionTask) {
    options.onPdfTextExtractionJoin?.(session.id);
    return await session.extractionTask;
  }
  if (await fs.stat(session.extractionPath).catch(() => null)) {
    if (session.extractionGenerated) return ensureLoaded(session);
    throw errorWithCode(
      "extraction_already_selected",
      "An extraction document was already supplied for this session.",
    );
  }
  session.extractionTask = (async () => {
    let beforeBytes;
    try {
      beforeBytes = await readSessionFile(session.pdfPath, MAX_PDF_BYTES);
    } catch {
      throw errorWithCode(
        "source_changed",
        "The session PDF changed or became unavailable before extraction.",
      );
    }
    const beforeSha256 = sha256(beforeBytes);
    if (
      !session.pdfSha256
      || beforeSha256 !== session.pdfSha256.toLowerCase()
    ) {
      throw errorWithCode(
        "source_changed",
        "The session PDF changed before text extraction.",
      );
    }

    const extraction = await extractPdfText(session.pdfPath, {
      pdfjsRoot: options.pdfjsRoot,
    });
    normalizePages(extraction);

    let afterBytes;
    try {
      afterBytes = await readSessionFile(session.pdfPath, MAX_PDF_BYTES);
    } catch {
      throw errorWithCode(
        "source_changed",
        "The session PDF changed or became unavailable during extraction.",
      );
    }
    const afterSha256 = sha256(afterBytes);
    if (
      afterSha256 !== beforeSha256
      || extraction.input.bytes !== afterBytes.length
      || extraction.input.sha256.toLowerCase() !== afterSha256
    ) {
      throw errorWithCode(
        "source_changed",
        "The session PDF changed during text extraction.",
      );
    }

    const serialized = `${JSON.stringify(extraction, null, 2)}\n`;
    const serializedBytes = Buffer.from(serialized, "utf8");
    if (serializedBytes.length > options.maxExtractionBytes) {
      throw errorWithCode(
        "extraction_too_large",
        "The extracted text exceeds the local extraction limit.",
      );
    }
    if (options.beforePdfTextExtractionPublish) {
      await options.beforePdfTextExtractionPublish(session.id);
    }
    await writeExclusiveText(session.extractionPath, serialized);
    session.extractionGenerated = true;
    session.loaded = null;
    return ensureLoaded(session);
  })();

  try {
    return await session.extractionTask;
  } finally {
    session.extractionTask = null;
  }
}

function buildBatchCorrections(loaded, inputPages) {
  if (!Array.isArray(inputPages) || inputPages.length === 0) {
    throw errorWithCode("batch_pages_invalid", "The batch export must contain at least one physical page.");
  }
  if (inputPages.length > loaded.extraction.pages.length) {
    throw errorWithCode("batch_pages_invalid", "The batch export contains more entries than physical pages.");
  }
  const identities = {
    pdf: { bytes: loaded.pdfBytes.length, sha256: loaded.pdfSha256 },
    extraction: { bytes: loaded.extractionBytes.length, sha256: loaded.extractionSha256 },
  };
  const correctionDocument = {
    schema: "tracefold.pdf-text-proofread.corrections",
    schemaVersion: 1,
    pdf: identities.pdf,
    extraction: identities.extraction,
    pages: [],
  };
  const seen = new Set();
  for (const input of inputPages) {
    if (
      !Number.isInteger(input?.pageNumber1)
      || input.pageNumber1 < 1
      || typeof input?.text !== "string"
    ) {
      throw errorWithCode("batch_page_invalid", "A batch page entry is invalid.");
    }
    if (seen.has(input.pageNumber1)) {
      throw errorWithCode("correction_page_duplicate", "A physical page is corrected more than once.");
    }
    seen.add(input.pageNumber1);
    if (input.text.includes("\0")) {
      throw errorWithCode("corrected_text_invalid", "Corrected text cannot contain NUL.");
    }
    const page = locatePhysicalPage(loaded.extraction, input.pageNumber1);
    if (page.textState !== "ExtractableText") {
      throw errorWithCode(
        "page_not_extractable",
        `Physical page ${input.pageNumber1} has no extractable text; OCR is not run.`,
      );
    }
    if (input.text === page.text) continue;
    correctionDocument.pages.push({
      pageNumber1: page.pageNumber1,
      expectedTextSha256: page.textSha256,
      text: input.text,
    });
  }
  if (correctionDocument.pages.length === 0) {
    throw errorWithCode("no_changes", "No physical page differs from its extracted text.");
  }
  correctionDocument.pages.sort((left, right) => left.pageNumber1 - right.pageNumber1);
  return correctionDocument;
}

async function persistProofreadResult(session, result, maximumBytes) {
  const serialized = `${JSON.stringify(result, null, 2)}\n`;
  const serializedBytes = Buffer.from(serialized, "utf8");
  if (serializedBytes.length > maximumBytes) {
    throw errorWithCode("result_too_large", "The proofread result exceeds the local result limit.");
  }
  const outputName = `proofread-${randomUUID()}.json`;
  const outputDirectory = path.join(session.directory, "results");
  const outputPath = path.join(outputDirectory, outputName);
  await fs.mkdir(outputDirectory, { recursive: true });
  await writeExclusiveText(outputPath, serialized);
  session.outputs.set(outputName, outputPath);
  return {
    status: "exported",
    outputPath,
    downloadUrl: `/api/sessions/${session.id}/results/${outputName}`,
    outputBytes: serializedBytes.length,
    outputSha256: sha256(serializedBytes),
    pageNumber1: result.corrections[0].pageNumber1,
    pageIndex0: result.corrections[0].pageIndex0,
    correctedPages: result.corrections.map((page) => ({
      pageNumber1: page.pageNumber1,
      pageIndex0: page.pageIndex0,
      pageLabel: page.pageLabel,
      correctedTextSha256: page.correctedTextSha256,
    })),
    ocr: false,
  };
}

async function serveFile(response, filePath, contentType, maximumBytes = MAX_STATIC_BYTES) {
  let stat;
  try {
    stat = await fs.stat(filePath);
  } catch {
    throw errorWithCode("static_unavailable", "The requested static file is unavailable.");
  }
  if (!stat.isFile() || stat.size > maximumBytes) {
    throw errorWithCode("static_unavailable", "The requested static file is unavailable.");
  }
  response.writeHead(200, {
    "Content-Type": contentType,
    "Content-Length": stat.size,
    "Cache-Control": "no-store",
  });
  await new Promise((resolve, reject) => {
    const stream = createReadStream(filePath);
    stream.on("error", reject);
    response.on("finish", resolve);
    stream.pipe(response);
  });
}

function createHandler(options) {
  const sessions = new Map();
  const sessionRoot = path.join(options.results, "sessions");
  return async (request, response) => {
    try {
      if (request.headers.host !== options.boundHost) {
        return sendError(response, 403, "host_rejected", "The request host is not the local proofread origin.");
      }
      if (
        request.method !== "GET"
        && request.headers.origin !== options.boundOrigin
        && request.headers["sec-fetch-site"] !== "same-origin"
      ) {
        return sendError(
          response,
          403,
          "origin_rejected",
          "Only the local proofread page may change or export a session.",
        );
      }
      if (request.method === "GET" && request.url === "/") {
        return await serveFile(
          response,
          path.join(options.uiRoot, "proofread.html"),
          "text/html; charset=utf-8",
        );
      }
      if (request.method === "POST" && request.url === "/api/shutdown") {
        sendJson(response, 200, { status: "stopping" });
        setImmediate(() => options.onShutdown?.());
        return;
      }
      if (request.url.startsWith("/app/")) {
        const relative = request.url.slice("/app/".length);
        const filePath = requirePathInside(options.uiRoot, relative);
        return await serveFile(
          response,
          filePath,
          mimeByExtension.get(path.extname(filePath).toLowerCase()) ?? "application/octet-stream",
        );
      }
      if (request.url.startsWith("/vendor/pdfjs/")) {
        const relative = request.url.slice("/vendor/pdfjs/".length);
        const filePath = requirePathInside(options.pdfjsRoot, relative);
        return await serveFile(
          response,
          filePath,
          mimeByExtension.get(path.extname(filePath).toLowerCase()) ?? "application/octet-stream",
        );
      }

      if (request.method === "POST" && request.url === "/api/sessions") {
        const id = randomUUID();
        const directory = path.join(sessionRoot, id);
        await fs.mkdir(directory, { recursive: false });
        sessions.set(id, {
          id,
          directory,
          pdfPath: path.join(directory, "source.pdf"),
          extractionPath: path.join(directory, "extraction.json"),
          pdfBytes: null,
          pdfSha256: null,
          extractionGenerated: false,
          extractionTask: null,
          outputs: new Map(),
        });
        return sendJson(response, 201, { status: "created", sessionId: id });
      }

      const sessionMatch = request.url.match(/^\/api\/sessions\/([0-9a-f-]{36})(?:\/(.*))?$/i);
      if (!sessionMatch) return sendError(response, 404, "not_found", "The local route is unavailable.");
      const session = sessions.get(sessionMatch[1]);
      if (!session) return sendError(response, 404, "session_not_found", "The local session is unavailable.");
      const suffix = sessionMatch[2] ?? "";

      if (request.method === "PUT" && suffix === "pdf") {
        if (session.pdfPath && await fs.stat(session.pdfPath).catch(() => null)) {
          return sendError(response, 409, "source_already_selected", "The PDF was already supplied.");
        }
        const bytes = await readBody(request, MAX_PDF_BYTES);
        if (bytes.length === 0) return sendError(response, 400, "pdf_empty", "The PDF is empty.");
        await writeFreshFile(session.pdfPath, bytes);
        session.pdfBytes = bytes.length;
        session.pdfSha256 = sha256(bytes);
        return sendJson(response, 201, {
          status: "stored",
          bytes: bytes.length,
          sha256: session.pdfSha256,
        });
      }
      if (request.method === "PUT" && suffix === "extraction") {
        if (session.extractionPath && await fs.stat(session.extractionPath).catch(() => null)) {
          return sendError(response, 409, "extraction_already_selected", "The extraction JSON was already supplied.");
        }
        const bytes = await readBody(request, MAX_EXTRACTION_BYTES);
        let extraction;
        try {
          extraction = JSON.parse(bytes.toString("utf8"));
        } catch {
          return sendError(response, 400, "json_invalid", "The extraction JSON is not valid JSON.");
        }
        normalizePages(extraction);
        await writeFreshFile(session.extractionPath, bytes);
        session.extractionGenerated = false;
        session.loaded = null;
        const loaded = await ensureLoaded(session);
        return sendJson(response, 201, {
          status: "stored",
          bytes: bytes.length,
          sha256: sha256(bytes),
          pages: extraction.pages.map(pageProjection),
          pdfBytes: loaded.pdfBytes.length,
          pdfSha256: loaded.pdfSha256,
        });
      }
      if (request.method === "POST" && suffix === "extract-text") {
        const extracted = await ensurePdfTextExtraction(session, options);
        return sendJson(response, 200, {
          status: "ready",
          sessionId: session.id,
          pdfBytes: extracted.pdfBytes.length,
          pdfSha256: extracted.pdfSha256,
          extractionBytes: extracted.extractionBytes.length,
          extractionSha256: extracted.extractionSha256,
          extractionGenerated: session.extractionGenerated,
          generatedExtractionPath: session.extractionPath,
          pages: extracted.extraction.pages.map(pageProjection),
          summary: structuredClone(extracted.extraction.summary),
        });
      }

      const loaded = await ensureLoaded(session);
      if (request.method === "PUT" && suffix === "import-result") {
        const requestBytes = await readBody(request, options.maxResultBytes);
        let priorResult;
        try {
          priorResult = JSON.parse(requestBytes.toString("utf8"));
        } catch {
          return sendError(
            response,
            400,
            "prior_result_json_invalid",
            "The prior proofread result is not valid JSON.",
          );
        }
        return sendJson(
          response,
          200,
          validatePriorProofreadResult(loaded, priorResult),
        );
      }
      if (request.method === "GET" && suffix === "pages") {
        return sendJson(response, 200, {
          status: "ready",
          sessionId: session.id,
          pdfBytes: loaded.pdfBytes.length,
          pdfSha256: loaded.pdfSha256,
          extractionBytes: loaded.extractionBytes.length,
          extractionSha256: loaded.extractionSha256,
          extractionGenerated: session.extractionGenerated,
          pages: loaded.extraction.pages.map(pageProjection),
        });
      }
      if (request.method === "GET" && suffix === "extraction") {
        const outputName = session.extractionGenerated
          ? "extraction.json"
          : "selected-extraction.json";
        response.writeHead(200, {
          "Content-Type": "application/json; charset=utf-8",
          "Content-Length": loaded.extractionBytes.length,
          "Content-Disposition": `attachment; filename="${outputName}"`,
          "Cache-Control": "no-store",
        });
        response.end(loaded.extractionBytes);
        return;
      }
      if (request.method === "GET" && suffix === "proofread-pages") {
        return sendJson(response, 200, {
          status: "ready",
          sessionId: session.id,
          pdfSha256: loaded.pdfSha256,
          extractionSha256: loaded.extractionSha256,
          pages: loaded.extraction.pages.map((page) => ({
            ...pageProjection(page),
            text: page.text,
          })),
        });
      }
      if (request.method === "GET" && suffix === "pdf") {
        response.writeHead(200, {
          "Content-Type": "application/pdf",
          "Content-Length": loaded.pdfBytes.length,
          "Cache-Control": "no-store",
        });
        response.end(loaded.pdfBytes);
        return;
      }
      const pageMatch = suffix.match(/^page\/([1-9]\d*)$/);
      if (request.method === "GET" && pageMatch) {
        const pageNumber1 = Number(pageMatch[1]);
        const page = loaded.extraction.pages[pageNumber1 - 1];
        if (!page) return sendError(response, 404, "page_not_found", "The requested physical page is unavailable.");
        return sendJson(response, 200, {
          status: "page",
          ...pageProjection(page),
          text: page.text,
        });
      }
      if (request.method === "POST" && suffix === "export") {
        const requestBytes = await readBody(request, MAX_REQUEST_BYTES);
        let input;
        try {
          input = JSON.parse(requestBytes.toString("utf8"));
        } catch {
          return sendError(response, 400, "request_invalid", "The export request is not valid JSON.");
        }
        if (!Number.isInteger(input?.pageNumber1) || typeof input?.text !== "string") {
          return sendError(response, 400, "request_invalid", "The export request has an invalid page or text.");
        }
        const identities = {
          pdf: { bytes: loaded.pdfBytes.length, sha256: loaded.pdfSha256 },
          extraction: {
            bytes: loaded.extractionBytes.length,
            sha256: loaded.extractionSha256,
          },
        };
        const corrections = buildCorrectionTemplate(
          loaded.extraction,
          identities,
          input.pageNumber1,
        );
        corrections.pages[0].text = input.text;
        const result = proofreadExtractedText(
          loaded.extraction,
          corrections,
          {
            ...identities,
            corrections: {
              bytes: Buffer.byteLength(`${JSON.stringify(corrections, null, 2)}\n`, "utf8"),
              sha256: sha256(Buffer.from(`${JSON.stringify(corrections, null, 2)}\n`, "utf8")),
            },
          },
        );
        return sendJson(
          response,
          201,
          await persistProofreadResult(session, result, options.maxResultBytes),
        );
      }
      if (request.method === "POST" && suffix === "export-batch") {
        const requestBytes = await readBody(request, MAX_REQUEST_BYTES);
        let input;
        try {
          input = JSON.parse(requestBytes.toString("utf8"));
        } catch {
          return sendError(response, 400, "request_invalid", "The batch export request is not valid JSON.");
        }
        const corrections = buildBatchCorrections(loaded, input?.pages);
        const correctionsBytes = Buffer.from(`${JSON.stringify(corrections, null, 2)}\n`, "utf8");
        const identities = {
          pdf: { bytes: loaded.pdfBytes.length, sha256: loaded.pdfSha256 },
          extraction: { bytes: loaded.extractionBytes.length, sha256: loaded.extractionSha256 },
        };
        const result = proofreadExtractedText(
          loaded.extraction,
          corrections,
          {
            pdf: identities.pdf,
            extraction: identities.extraction,
            corrections: {
              bytes: correctionsBytes.length,
              sha256: sha256(correctionsBytes),
            },
          },
        );
        return sendJson(
          response,
          201,
          await persistProofreadResult(session, result, options.maxResultBytes),
        );
      }
      const resultMatch = suffix.match(/^results\/(proofread-[0-9a-f-]+\.json)$/i);
      if (request.method === "GET" && resultMatch) {
        const filePath = session.outputs.get(resultMatch[1]);
        if (!filePath) return sendError(response, 404, "result_not_found", "The result is unavailable.");
        return await serveFile(
          response,
          filePath,
          "application/json; charset=utf-8",
          options.maxResultBytes,
        );
      }
      return sendError(response, 404, "not_found", "The local route is unavailable.");
    } catch (error) {
      const status =
        error.code === "request_too_large" || error.code === "input_size_invalid" ? 413 :
        error.code === "path_escape" ? 403 : 422;
      return sendError(response, status, error.code ?? "local_request_failed", error.message);
    }
  };
}

export async function startServer(options) {
  const maxResultBytes = options.maxResultBytes ?? MAX_RESULT_BYTES;
  const maxExtractionBytes =
    options.maxExtractionBytes ?? MAX_EXTRACTION_BYTES;
  if (!Number.isSafeInteger(maxResultBytes) || maxResultBytes < 1) {
    throw errorWithCode("result_limit_invalid", "The result limit must be a positive integer.");
  }
  if (!Number.isSafeInteger(maxExtractionBytes) || maxExtractionBytes < 1) {
    throw errorWithCode(
      "extraction_limit_invalid",
      "The extraction limit must be a positive integer.",
    );
  }
  await fs.mkdir(options.results, { recursive: true });
  await fs.mkdir(path.join(options.results, "sessions"), { recursive: true });
  const server = http.createServer();
  let closeResolve;
  const closed = new Promise((resolve) => { closeResolve = resolve; });
  const closeServer = () => new Promise((resolve) => {
    server.close(() => resolve());
    server.closeAllConnections?.();
  });
  const handlerOptions = {
    ...options,
    maxResultBytes,
    maxExtractionBytes,
    onShutdown: () => { closeServer().then(closeResolve); },
  };
  const handler = createHandler(handlerOptions);
  server.on("request", handler);
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(options.port, "127.0.0.1", resolve);
  });
  const address = server.address();
  handlerOptions.boundHost = `127.0.0.1:${address.port}`;
  handlerOptions.boundOrigin = `http://${handlerOptions.boundHost}`;
  return {
    url: `http://127.0.0.1:${address.port}/`,
    boundHost: handlerOptions.boundHost,
    boundOrigin: handlerOptions.boundOrigin,
    server,
    closed,
    close: closeServer,
  };
}

async function requestJson(url, options = {}) {
  const headers = { ...(options.headers ?? {}) };
  if ((options.method ?? "GET") !== "GET" && !headers.Origin) {
    headers.Origin = new URL(url).origin;
  }
  const response = await fetch(url, { ...options, headers });
  const text = await response.text();
  let value;
  try {
    value = JSON.parse(text);
  } catch {
    value = text;
  }
  return { response, value };
}

async function verifyServer(options) {
  if (!options.samples) {
    throw errorWithCode("samples_required", "--samples is required for --verify-only.");
  }
  const textPdfPath = path.join(options.samples, "text.pdf");
  const textExtractionPath = path.join(options.samples, "text.extracted.json");
  const imagePdfPath = path.join(options.samples, "image-only.pdf");
  const imageExtractionPath = path.join(options.samples, "image-only.extracted.json");
  const [textPdf, textExtraction, imagePdf, imageExtraction] = await Promise.all([
    fs.readFile(textPdfPath),
    fs.readFile(textExtractionPath),
    fs.readFile(imagePdfPath),
    fs.readFile(imageExtractionPath),
  ]);
  const textPdfSha = sha256(textPdf);
  const textExtractionSha = sha256(textExtraction);
  const imagePdfSha = sha256(imagePdf);
  const imageExtractionSha = sha256(imageExtraction);
  const textExtractionDocument = JSON.parse(textExtraction.toString("utf8"));
  const gate = createPageRequestGate();
  const first = gate.begin("session", 1);
  gate.begin("session", 3);
  if (gate.accepts(first, "session", 1)) {
    throw errorWithCode("late_result_gate_failed", "A late page result was accepted after a page change.");
  }

  const app = await startServer({ ...options, port: 0 });
  try {
    const html = await fetch(app.url);
    if (!html.ok || !html.headers.get("content-type")?.includes("text/html")) {
      throw errorWithCode("static_html_failed", "The local HTML entry is unavailable.");
    }
    const searchModule = await fetch(`${app.url}app/proofread-search.js`);
    const searchModuleText = await searchModule.text();
    if (
      !searchModule.ok
      || !searchModuleText.includes("searchProofreadPages")
      || !searchModuleText.includes("mapPdfTextSearchHitToItems")
    ) {
      throw errorWithCode(
        "proofread_search_module_failed",
        "The cross-page proofread search module is unavailable.",
      );
    }
    const stylesheet = await fetch(`${app.url}app/proofread.css`);
    const stylesheetText = await stylesheet.text();
    if (
      !stylesheet.ok
      || !stylesheetText.includes("--font-height")
      || !stylesheetText.includes("--scale-x")
      || !stylesheetText.includes("--rotate")
      || !stylesheetText.includes("--min-font-size")
      || !stylesheetText.includes("--user-unit")
      || !stylesheetText.includes('data-main-rotation="90"')
    ) {
      throw errorWithCode(
        "proofread_text_layer_css_failed",
        "The frozen PDF.js text-layer styles are unavailable.",
      );
    }
    const copyModule = await fetch(`${app.url}app/proofread-copy.js`);
    if (!copyModule.ok || !(await copyModule.text()).includes("composeProofreadText")) {
      throw errorWithCode(
        "proofread_copy_module_failed",
        "The whole-document proofread copy module is unavailable.",
      );
    }
    const zoomModule = await fetch(`${app.url}app/proofread-zoom.js`);
    if (!zoomModule.ok || !(await zoomModule.text()).includes("renderScaleForZoom")) {
      throw errorWithCode(
        "proofread_zoom_module_failed",
        "The bounded PDF preview zoom module is unavailable.",
      );
    }
    const pdfjs = await fetch(`${app.url}vendor/pdfjs/build/pdf.mjs`);
    if (!pdfjs.ok || !(await pdfjs.text()).includes("class TextLayer")) {
      throw errorWithCode(
        "pdfjs_asset_failed",
        "The fixed PDF.js browser asset is unavailable.",
      );
    }
    const pdfjsWorker = await fetch(`${app.url}vendor/pdfjs/build/pdf.worker.mjs`);
    if (!pdfjsWorker.ok) {
      throw errorWithCode("pdfjs_worker_asset_failed", "The fixed PDF.js browser worker is unavailable.");
    }

    const createSession = await requestJson(`${app.url}api/sessions`, { method: "POST" });
    if (createSession.response.status !== 201) throw errorWithCode("session_create_failed", "The local session could not be created.");
    const sessionId = createSession.value.sessionId;
    let upload = await requestJson(`${app.url}api/sessions/${sessionId}/pdf`, {
      method: "PUT",
      headers: { "Content-Type": "application/pdf" },
      body: textPdf,
    });
    if (upload.response.status !== 201) throw errorWithCode("pdf_upload_failed", "The synthetic PDF upload failed.");
    upload = await requestJson(`${app.url}api/sessions/${sessionId}/extraction`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: textExtraction,
    });
    if (upload.response.status !== 201) throw errorWithCode("extraction_upload_failed", "The synthetic extraction upload failed.");
    const pages = await requestJson(`${app.url}api/sessions/${sessionId}/pages`);
    if (pages.response.status !== 200 || pages.value.pages.length !== 3) {
      throw errorWithCode("pages_failed", "The synthetic three-page extraction was not exposed.");
    }
    const proofreadPages = await requestJson(
      `${app.url}api/sessions/${sessionId}/proofread-pages`,
    );
    if (
      proofreadPages.response.status !== 200
      || proofreadPages.value.sessionId !== sessionId
      || proofreadPages.value.pdfSha256 !== textPdfSha
      || proofreadPages.value.extractionSha256 !== textExtractionSha
      || proofreadPages.value.pages.length !== 3
      || typeof proofreadPages.value.pages[2].text !== "string"
    ) {
      throw errorWithCode(
        "proofread_pages_failed",
        "The identity-bound physical-page proofread corpus was not exposed.",
      );
    }
    const draftSearch = searchProofreadPages(
      proofreadPages.value.pages,
      [{ pageNumber1: 3, text: "verify unique draft token" }],
      "unique draft token",
    );
    if (
      draftSearch.hits.length !== 1
      || draftSearch.hits[0].pageNumber1 !== 3
      || draftSearch.hits[0].textSource !== "draft"
    ) {
      throw errorWithCode(
        "proofread_draft_search_failed",
        "The bundled cross-page search did not locate the physical-page draft.",
      );
    }
    const page3 = await requestJson(`${app.url}api/sessions/${sessionId}/page/3`);
    if (page3.response.status !== 200 || page3.value.pageNumber1 !== 3) {
      throw errorWithCode("page3_failed", "Physical page 3 was not exposed.");
    }
    const correctedText = "人工校对页：Offline PDF sample - source page 3\n第二行：可视校对已写入新结果。";
    const exported = await requestJson(`${app.url}api/sessions/${sessionId}/export`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ pageNumber1: 3, text: correctedText }),
    });
    if (exported.response.status !== 201 || exported.value.pageNumber1 !== 3) {
      throw errorWithCode("export_failed", "The visual proofread export failed.");
    }
    const resultResponse = await fetch(`${app.url}${exported.value.downloadUrl.slice(1)}`);
    if (!resultResponse.ok) throw errorWithCode("result_unreadable", "The exported result could not be read.");
    const result = await resultResponse.json();
    if (
      result.status !== "Passed"
      || result.pages[2].pageNumber1 !== 3
      || result.pages[2].text !== correctedText
      || result.source.pdf.sha256 !== textPdfSha
      || result.source.extraction.sha256 !== textExtractionSha
    ) {
      throw errorWithCode("result_contract_failed", "The exported result did not match the existing proofread contract.");
    }
    const importedPrior = await requestJson(
      `${app.url}api/sessions/${sessionId}/import-result`,
      {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(result),
      },
    );
    if (
      importedPrior.response.status !== 200
      || importedPrior.value.importedDrafts?.length !== 1
      || importedPrior.value.importedDrafts[0].pageNumber1 !== 3
      || importedPrior.value.importedDrafts[0].text !== correctedText
      || importedPrior.value.rawCorrectionsBytesVerified !== false
    ) {
      throw errorWithCode(
        "prior_result_import_failed",
        "The exported result could not be validated and resumed as a draft.",
      );
    }
    const pdfOnlyCreate = await requestJson(
      `${app.url}api/sessions`,
      { method: "POST" },
    );
    const pdfOnlyId = pdfOnlyCreate.value.sessionId;
    const pdfOnlyUpload = await requestJson(
      `${app.url}api/sessions/${pdfOnlyId}/pdf`,
      {
        method: "PUT",
        headers: { "Content-Type": "application/pdf" },
        body: textPdf,
      },
    );
    if (pdfOnlyUpload.response.status !== 201) {
      throw errorWithCode(
        "pdf_only_upload_failed",
        "The PDF-only verification session upload failed.",
      );
    }
    const pdfOnlyExtraction = await requestJson(
      `${app.url}api/sessions/${pdfOnlyId}/extract-text`,
      { method: "POST" },
    );
    if (
      pdfOnlyExtraction.response.status !== 200
      || pdfOnlyExtraction.value.extractionGenerated !== true
      || pdfOnlyExtraction.value.extractionSha256 !== textExtractionSha
      || pdfOnlyExtraction.value.summary?.extractableTextPages !== 3
    ) {
      throw errorWithCode(
        "pdf_only_extraction_failed",
        "The PDF-only session did not reproduce the fixed extracted-text document.",
      );
    }
    const generatedExtraction = await fetch(
      `${app.url}api/sessions/${pdfOnlyId}/extraction`,
    );
    if (
      !generatedExtraction.ok
      || !Buffer.from(await generatedExtraction.arrayBuffer())
        .equals(textExtraction)
    ) {
      throw errorWithCode(
        "generated_extraction_mismatch",
        "The generated extraction download did not preserve the fixed bytes.",
      );
    }
    const pdfOnlyImport = await requestJson(
      `${app.url}api/sessions/${pdfOnlyId}/import-result`,
      {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(result),
      },
    );
    if (
      pdfOnlyImport.response.status !== 200
      || pdfOnlyImport.value.importedDrafts?.length !== 1
      || pdfOnlyImport.value.importedDrafts[0].pageNumber1 !== 3
    ) {
      throw errorWithCode(
        "pdf_only_resume_failed",
        "A PDF-only session could not validate and resume the prior result.",
      );
    }
    const batchExport = await requestJson(`${app.url}api/sessions/${sessionId}/export-batch`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        pages: [
          { pageNumber1: 1, text: "离线样本第1页批量校正。" },
          { pageNumber1: 2, text: textExtractionDocument.pages[1].text },
          { pageNumber1: 3, text: correctedText },
        ],
      }),
    });
    if (
      batchExport.response.status !== 201
      || !Array.isArray(batchExport.value.correctedPages)
      || batchExport.value.correctedPages.length !== 2
      || batchExport.value.correctedPages[0].pageNumber1 !== 1
      || batchExport.value.correctedPages[1].pageNumber1 !== 3
    ) {
      throw errorWithCode("batch_export_failed", "The multi-page visual proofread export failed.");
    }
    const batchResultResponse = await fetch(`${app.url}${batchExport.value.downloadUrl.slice(1)}`);
    if (!batchResultResponse.ok) {
      throw errorWithCode("batch_result_unreadable", "The multi-page result could not be read.");
    }
    const batchResult = await batchResultResponse.json();
    if (
      batchResult.status !== "Passed"
      || batchResult.corrections.length !== 2
      || batchResult.corrections[0].pageNumber1 !== 1
      || batchResult.corrections[1].pageNumber1 !== 3
      || batchResult.pages[1].text !== textExtractionDocument.pages[1].text
    ) {
      throw errorWithCode("batch_result_contract_failed", "The multi-page result did not preserve the existing contract.");
    }
    const originalTextPdf = await fs.readFile(textPdfPath);
    const originalTextExtraction = await fs.readFile(textExtractionPath);
    if (sha256(originalTextPdf) !== textPdfSha || sha256(originalTextExtraction) !== textExtractionSha) {
      throw errorWithCode("source_mutated", "The source PDF or extraction was modified.");
    }

    const wrong = await requestJson(`${app.url}api/sessions`, { method: "POST" });
    const wrongId = wrong.value.sessionId;
    await requestJson(`${app.url}api/sessions/${wrongId}/pdf`, {
      method: "PUT",
      headers: { "Content-Type": "application/pdf" },
      body: textPdf,
    });
    const wrongUpload = await requestJson(`${app.url}api/sessions/${wrongId}/extraction`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: imageExtraction,
    });
    if (wrongUpload.response.status !== 422 || wrongUpload.value.code !== "pdf_identity_mismatch") {
      throw errorWithCode("wrong_source_not_rejected", "The visual entry accepted a wrong extraction source.");
    }

    const imageSession = await requestJson(`${app.url}api/sessions`, { method: "POST" });
    const imageId = imageSession.value.sessionId;
    await requestJson(`${app.url}api/sessions/${imageId}/pdf`, {
      method: "PUT",
      headers: { "Content-Type": "application/pdf" },
      body: imagePdf,
    });
    await requestJson(`${app.url}api/sessions/${imageId}/extraction`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: imageExtraction,
    });
    const imageOnlyFromPdf = await requestJson(`${app.url}api/sessions`, {
      method: "POST",
    });
    const imageOnlyFromPdfId = imageOnlyFromPdf.value.sessionId;
    await requestJson(`${app.url}api/sessions/${imageOnlyFromPdfId}/pdf`, {
      method: "PUT",
      headers: { "Content-Type": "application/pdf" },
      body: imagePdf,
    });
    const imageOnlyExtractionResult = await requestJson(
      `${app.url}api/sessions/${imageOnlyFromPdfId}/extract-text`,
      { method: "POST" },
    );
    if (
      imageOnlyExtractionResult.response.status !== 200
      || imageOnlyExtractionResult.value.summary
        ?.noExtractableTextPages !== 1
      || imageOnlyExtractionResult.value.pages?.[0]?.textState
        !== "NoExtractableText"
    ) {
      throw errorWithCode(
        "pdf_only_image_classification_failed",
        "The PDF-only image fixture was not classified as having no text layer.",
      );
    }
    const imagePage = await requestJson(`${app.url}api/sessions/${imageId}/page/1`);
    if (imagePage.response.status !== 200 || imagePage.value.textState !== "NoExtractableText") {
      throw errorWithCode("image_page_not_marked", "The image-only page was not marked as having no text layer.");
    }

    if (sha256(imagePdf) !== imagePdfSha || sha256(imageExtraction) !== imageExtractionSha) {
      throw errorWithCode("image_source_mutated", "The image-only source fixture was modified.");
    }
    return {
      schema: "tracefold.pdf-text-proofread-ui.verify",
      version: 1,
      status: "Passed",
      pages: pages.value.pages.length,
      pageLabels: pages.value.pages.map((page) => page.pageLabel),
      duplicateLabelPages: pages.value.pages
        .filter((page) => page.labelOccurrences > 1)
        .map((page) => page.pageNumber1),
      correctedPageNumber1: exported.value.pageNumber1,
      correctedPageIndex0: exported.value.pageIndex0,
      resultSha256: exported.value.outputSha256,
      batchCorrectedPages: batchExport.value.correctedPages.length,
      batchResultSha256: batchExport.value.outputSha256,
      pdfJsWorkerAvailable: true,
      wrongSourceRejected: true,
      imageOnlyPageNotOcred: true,
      latePageResultRejected: true,
      proofreadSearchModuleAvailable: true,
      proofreadCopyModuleAvailable: true,
      proofreadZoomModuleAvailable: true,
      pdfJsTextLayerAvailable: true,
      proofreadTextLayerCssAvailable: true,
      proofreadPagesIdentityBound: true,
      proofreadDraftSearchOpenedPhysicalPage: 3,
      priorResultImported: true,
      pdfOnlyExtractionImported: true,
      pdfOnlyExtractionBytesMatched: true,
      pdfOnlyImageOnlyAcceptedWithoutOcr: true,
      sourceBytesUnchanged: true,
      gui: "NotStarted",
    };
  } finally {
    await app.close();
  }
}

function openBrowser(url) {
  const child = spawn(
    process.env.ComSpec ?? "cmd.exe",
    ["/d", "/c", "start", "", url],
    { detached: true, stdio: "ignore", windowsHide: true },
  );
  child.unref();
}

async function main(argv) {
  let options;
  try {
    options = parseArgs(argv);
  } catch (error) {
    console.error(JSON.stringify({ status: "error", code: error.code ?? "argument_error", message: error.message }));
    console.error(usage());
    return 2;
  }
  if (options.help) {
    console.log(usage());
    return 0;
  }
  if (options.verifyOnly) {
    try {
      const result = await verifyServer(options);
      console.log(JSON.stringify(result));
      return 0;
    } catch (error) {
      console.error(JSON.stringify({ status: "error", code: error.code ?? "verify_failed", message: error.message }));
      return 1;
    }
  }
  if (!options.samples) {
    console.error("A --samples directory is required. Use Launch-PdfText-Proofread.cmd for the prepared package.");
    return 2;
  }
  const app = await startServer(options);
  console.log(`PDF text proofread UI: ${app.url}`);
  console.log(`Run results: ${options.results}`);
  if (options.open) openBrowser(app.url);
  const signal = () => {
    app.close().finally(() => process.exit(0));
  };
  process.once("SIGINT", signal);
  process.once("SIGTERM", signal);
  await app.closed;
  return 0;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  process.exitCode = await main(process.argv.slice(2));
}
