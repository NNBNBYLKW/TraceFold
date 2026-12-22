#!/usr/bin/env node

import { createHash, randomUUID } from "node:crypto";
import { spawn } from "node:child_process";
import { promises as fs } from "node:fs";
import { createServer } from "node:http";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import {
  MAX_TRANSCRIPT_INPUT_BYTES,
  normalizeTranscript,
  renderTranscript,
  validateTranscriptDocument,
} from "../TraceFold.Media.TranscriptExport/TranscriptExport.mjs";
import {
  applyProofreading,
  createProofreadingTemplate,
  serializeTranscriptDocument,
} from "../TraceFold.Media.TranscriptExport/TranscriptProofread.mjs";
import {
  isWhisperJsonDocument,
  normalizeWhisperTranscript,
  WHISPER_JSON_SOURCE_KIND,
} from "./WhisperTranscriptImport.mjs";
import {
  MERGED_TIMELINE_KIND,
} from "./WhisperSegmentTimelineMerge.mjs";

const moduleDirectory = path.dirname(fileURLToPath(import.meta.url));
const defaultWebRoot = path.join(moduleDirectory, "web");
const MAX_EXPORT_REQUEST_BYTES = 24 * 1024 * 1024;
const MAX_RESUME_REQUEST_BYTES = 48 * 1024 * 1024;
const ASSET_TYPES = new Map([
  ["/", ["index.html", "text/html; charset=utf-8"]],
  ["/index.html", ["index.html", "text/html; charset=utf-8"]],
  ["/review.js", ["review.js", "text/javascript; charset=utf-8"]],
  ["/review-core.js", ["review-core.js", "text/javascript; charset=utf-8"]],
  ["/review.css", ["review.css", "text/css; charset=utf-8"]],
]);

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function decodeUtf8(bytes) {
  return new TextDecoder("utf-8", { fatal: true }).decode(bytes);
}

function reviewError(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

function parseJsonBytes(bytes, code, message) {
  try {
    return JSON.parse(decodeUtf8(bytes));
  } catch (cause) {
    throw reviewError(code, message, cause);
  }
}

function normalizedSha256(value, code, message) {
  if (typeof value !== "string" || !/^[a-fA-F0-9]{64}$/u.test(value)) {
    throw reviewError(code, message);
  }
  return value.toLowerCase();
}

function mergedAudioBinding(document) {
  const imported = document?.import;
  if (
    imported === null
    || typeof imported !== "object"
    || Array.isArray(imported)
    || imported.kind !== MERGED_TIMELINE_KIND
  ) {
    return null;
  }
  const audio = imported.audio;
  if (
    audio === null
    || typeof audio !== "object"
    || Array.isArray(audio)
    || !Number.isSafeInteger(audio.lengthBytes)
    || audio.lengthBytes <= 0
    || !Number.isSafeInteger(audio.durationMs)
    || audio.durationMs <= 0
    || audio.durationEvidence !== "operator-declared"
  ) {
    throw reviewError(
      "merged_audio_binding_invalid",
      "The merged transcript has an invalid declared audio binding.",
    );
  }
  return {
    lengthBytes: audio.lengthBytes,
    sha256: normalizedSha256(
      audio.sha256,
      "merged_audio_binding_invalid",
      "The merged transcript audio SHA-256 is invalid.",
    ),
    durationMs: audio.durationMs,
    durationEvidence: audio.durationEvidence,
  };
}

export function prepareReviewSource(bytes) {
  if (!Buffer.isBuffer(bytes) || bytes.length === 0 || bytes.length > MAX_TRANSCRIPT_INPUT_BYTES) {
    const error = new Error(
      `Segments JSON must contain 1..${MAX_TRANSCRIPT_INPUT_BYTES} bytes.`,
    );
    error.code = "input_size_invalid";
    throw error;
  }
  let document;
  try {
    document = JSON.parse(decodeUtf8(bytes));
  } catch (cause) {
    const error = new Error("Segments JSON is not valid UTF-8 JSON.", { cause });
    error.code = "input_json_invalid";
    throw error;
  }
  const rawSourceSha256 = sha256(bytes);
  if (isWhisperJsonDocument(document)) {
    const normalizedDocument = normalizeWhisperTranscript(
      document,
      rawSourceSha256,
    );
    const normalizedBytes = Buffer.from(
      serializeTranscriptDocument(normalizedDocument),
      "utf8",
    );
    const sourceSha256 = sha256(normalizedBytes);
    const audioBinding = mergedAudioBinding(normalizedDocument);
    return {
      sourceKind: WHISPER_JSON_SOURCE_KIND,
      rawSourceSha256,
      normalizedSegmentJsonSha256: sourceSha256,
      sourceSha256,
      translationStatus: "source-language",
      audioBinding,
      document: normalizedDocument,
      template: createProofreadingTemplate(
        normalizedDocument,
        sourceSha256,
      ),
    };
  }

  const sourceSha256 = rawSourceSha256;
  const audioBinding = mergedAudioBinding(document);
  return {
    sourceKind: "segments-v1",
    rawSourceSha256,
    normalizedSegmentJsonSha256: null,
    sourceSha256,
    translationStatus: null,
    audioBinding,
    document,
    template: createProofreadingTemplate(document, sourceSha256),
  };
}

export function resumeReviewCorrections(sourceBytes, correctionBytes) {
  if (!Buffer.isBuffer(correctionBytes)
      || correctionBytes.length === 0
      || correctionBytes.length > MAX_TRANSCRIPT_INPUT_BYTES) {
    throw reviewError(
      "resume_corrections_size_invalid",
      `Corrections JSON must contain 1..${MAX_TRANSCRIPT_INPUT_BYTES} bytes.`,
    );
  }
  const source = prepareReviewSource(sourceBytes);
  const correctedDocument = parseJsonBytes(
    correctionBytes,
    "resume_corrections_json_invalid",
    "Corrections JSON is not valid UTF-8 JSON.",
  );
  const correctedSegments = validateTranscriptDocument(correctedDocument);
  const proofreading = correctedDocument.proofreading;
  if (
    proofreading === null
    || typeof proofreading !== "object"
    || Array.isArray(proofreading)
  ) {
    throw reviewError(
      "resume_proofreading_invalid",
      "Corrections JSON has no proofreading receipt.",
    );
  }
  const boundSourceSha256 = normalizedSha256(
    proofreading.sourceSha256,
    "resume_source_sha_invalid",
    "Corrections proofreading.sourceSha256 is invalid.",
  );
  if (boundSourceSha256 !== source.sourceSha256) {
    throw reviewError(
      "resume_source_mismatch",
      "The correction file belongs to different source bytes.",
    );
  }

  const baseCorrections = source.template.corrections;
  if (correctedSegments.length !== baseCorrections.length) {
    throw reviewError(
      "resume_segment_count_mismatch",
      "The correction file has a different physical segment count.",
    );
  }
  const importedCorrections = baseCorrections.map((correction, index) => {
    const corrected = correctedSegments[index];
    if (
      corrected.startMs !== correction.expectedStartMs
      || corrected.endMs !== correction.expectedEndMs
    ) {
      throw reviewError(
        "resume_segment_timing_mismatch",
        `Correction segment ${index} timing differs from the original source.`,
      );
    }
    return {
      ...correction,
      correctedText: corrected.text,
    };
  });
  const applied = applyProofreading(
    source.document,
    source.sourceSha256,
    {
      ...source.template,
      corrections: importedCorrections,
    },
  );
  if (
    !Number.isSafeInteger(proofreading.correctionsApplied)
    || proofreading.correctionsApplied
      !== applied.proofreading.correctionsApplied
  ) {
    throw reviewError(
      "resume_revision_count_mismatch",
      "Corrections proofreading.correctionsApplied does not match its text changes.",
    );
  }

  const resumedTemplate = {
    ...source.template,
    corrections: source.template.corrections.map(
      (correction, index) => ({
        ...correction,
        correctedText: applied.segments[index].text,
      }),
    ),
  };
  return {
    sourceKind: source.sourceKind,
    rawSourceSha256: source.rawSourceSha256,
    normalizedSegmentJsonSha256: source.normalizedSegmentJsonSha256,
    translationStatus: source.translationStatus,
    audioBinding: source.audioBinding,
    sourceSha256: source.sourceSha256,
    correctionsApplied: applied.proofreading.correctionsApplied,
    template: resumedTemplate,
  };
}

export function buildReviewExport(sourceBytes, corrections, format) {
  if (!["txt", "srt", "vtt"].includes(format)) {
    const error = new Error("format must be txt, srt or vtt.");
    error.code = "format_invalid";
    throw error;
  }
  const source = prepareReviewSource(sourceBytes);
  const corrected = applyProofreading(
    source.document,
    source.sourceSha256,
    corrections,
  );
  const exportedText = renderTranscript(
    normalizeTranscript(corrected),
    format,
  );
  return {
    sourceKind: source.sourceKind,
    rawSourceSha256: source.rawSourceSha256,
    normalizedSegmentJsonSha256: source.normalizedSegmentJsonSha256,
    translationStatus: source.translationStatus,
    sourceSha256: source.sourceSha256,
    correctedSha256: sha256(Buffer.from(
      serializeTranscriptDocument(corrected),
      "utf8",
    )),
    correctionsApplied: corrected.proofreading.correctionsApplied,
    correctedJson: serializeTranscriptDocument(corrected),
    exportedText,
  };
}

function sendJson(response, status, value) {
  const body = Buffer.from(JSON.stringify(value), "utf8");
  response.writeHead(status, {
    "Content-Type": "application/json; charset=utf-8",
    "Content-Length": body.length,
    "Cache-Control": "no-store",
    "X-Content-Type-Options": "nosniff",
  });
  response.end(body);
}

function sendApiError(response, error) {
  const status = error.code === "request_too_large" ? 413 : 400;
  sendJson(response, status, {
    status: "error",
    code: error.code ?? "review_failed",
    message: error.message,
  });
}

async function readBody(request, limit) {
  const declared = Number(request.headers["content-length"] ?? "");
  if (Number.isFinite(declared) && declared > limit) {
    const error = new Error(`Request body exceeds ${limit} bytes.`);
    error.code = "request_too_large";
    throw error;
  }
  const chunks = [];
  let bytes = 0;
  for await (const chunk of request) {
    bytes += chunk.length;
    if (bytes > limit) {
      const error = new Error(`Request body exceeds ${limit} bytes.`);
      error.code = "request_too_large";
      throw error;
    }
    chunks.push(chunk);
  }
  return Buffer.concat(chunks);
}

function decodeBase64Field(value, fieldName) {
  if (typeof value !== "string" || value.length === 0) {
    throw reviewError(
      "source_base64_invalid",
      `${fieldName} is required.`,
    );
  }
  let bytes;
  try {
    bytes = Buffer.from(value, "base64");
  } catch (cause) {
    throw reviewError(
      "source_base64_invalid",
      `${fieldName} is invalid.`,
      cause,
    );
  }
  const canonical = bytes.toString("base64").replace(/=+$/u, "");
  if (canonical !== value.replace(/=+$/u, "")) {
    throw reviewError(
      "source_base64_invalid",
      `${fieldName} is not canonical.`,
    );
  }
  return bytes;
}

function decodeSourceBase64(value) {
  return decodeBase64Field(value, "sourceBase64");
}

async function serveAsset(response, webRoot, pathname) {
  const entry = ASSET_TYPES.get(pathname);
  if (!entry) {
    response.writeHead(404, {
      "Content-Type": "text/plain; charset=utf-8",
      "Cache-Control": "no-store",
      "X-Content-Type-Options": "nosniff",
    });
    response.end("Not found");
    return;
  }
  const [file, contentType] = entry;
  let bytes;
  try {
    bytes = await fs.readFile(path.join(webRoot, file));
  } catch {
    response.writeHead(500, { "Content-Type": "text/plain; charset=utf-8" });
    response.end("Asset unavailable");
    return;
  }
  const headers = {
    "Content-Type": contentType,
    "Content-Length": bytes.length,
    "Cache-Control": "no-store",
    "X-Content-Type-Options": "nosniff",
  };
  if (contentType.startsWith("text/html")) {
    headers["Content-Security-Policy"] =
      "default-src 'none'; script-src 'self'; style-src 'self'; " +
      "media-src blob:; connect-src 'self'; img-src 'none'; " +
      "object-src 'none'; base-uri 'none'; form-action 'none'";
  }
  response.writeHead(200, headers);
  response.end(bytes);
}

export function createTranscriptReviewServer(options = {}) {
  const webRoot = path.resolve(options.webRoot ?? defaultWebRoot);
  const reviewId = options.reviewId ?? randomUUID();
  const server = createServer(async (request, response) => {
    try {
      const url = new URL(request.url ?? "/", "http://127.0.0.1");
      if (url.search || url.hash) {
        sendJson(response, 400, { status: "error", code: "query_rejected" });
        return;
      }
      if (request.method === "GET" || request.method === "HEAD") {
        if (url.pathname === "/api/health") {
          sendJson(response, 200, {
            status: "ok",
            service: "tracefold.transcript-review/v1",
            reviewId,
            autoPlay: false,
            externalNetwork: false,
          });
          return;
        }
        await serveAsset(response, webRoot, url.pathname);
        return;
      }
      if (request.method !== "POST") {
        sendJson(response, 405, { status: "error", code: "method_rejected" });
        return;
      }
      if (url.pathname === "/api/prepare") {
        const bytes = await readBody(request, MAX_TRANSCRIPT_INPUT_BYTES);
        const prepared = prepareReviewSource(bytes);
        sendJson(response, 200, {
          status: "ok",
          sourceKind: prepared.sourceKind,
          rawSourceSha256: prepared.rawSourceSha256,
          normalizedSegmentJsonSha256:
            prepared.normalizedSegmentJsonSha256,
          translationStatus: prepared.translationStatus,
          audioBinding: prepared.audioBinding,
          sourceSha256: prepared.sourceSha256,
          template: prepared.template,
        });
        return;
      }
      if (url.pathname === "/api/export") {
        const bytes = await readBody(request, MAX_EXPORT_REQUEST_BYTES);
        let body;
        try {
          body = JSON.parse(decodeUtf8(bytes));
        } catch (cause) {
          const error = new Error("Export request is not valid UTF-8 JSON.", { cause });
          error.code = "export_request_invalid";
          throw error;
        }
        const sourceBytes = decodeSourceBase64(body.sourceBase64);
        const result = buildReviewExport(
          sourceBytes,
          body.corrections,
          body.format,
        );
        sendJson(response, 200, { status: "ok", ...result });
        return;
      }
      if (url.pathname === "/api/resume") {
        const bytes = await readBody(request, MAX_RESUME_REQUEST_BYTES);
        const body = parseJsonBytes(
          bytes,
          "resume_request_invalid",
          "Resume request is not valid UTF-8 JSON.",
        );
        const sourceBytes = decodeSourceBase64(body.sourceBase64);
        const correctionBytes = decodeBase64Field(
          body.correctionBase64,
          "correctionBase64",
        );
        const result = resumeReviewCorrections(
          sourceBytes,
          correctionBytes,
        );
        sendJson(response, 200, { status: "ok", ...result });
        return;
      }
      sendJson(response, 404, { status: "error", code: "api_not_found" });
    } catch (error) {
      sendApiError(response, error);
    }
  });
  server.reviewId = reviewId;
  return server;
}

function usage() {
  return [
    "Usage:",
    "  node TranscriptReviewServer.mjs [--port 0..65535] [--open] [--verify-only]",
    "",
    "The server binds only 127.0.0.1. The browser loads audio, schemaVersion:1 segments or whisper.cpp -oj/-ojf JSON only through explicit user file selection.",
  ].join("\n");
}

export function parseArguments(argv) {
  let port = 0;
  let open = false;
  let verifyOnly = false;
  for (let index = 0; index < argv.length; index += 1) {
    const argument = argv[index];
    if (argument === "--help" || argument === "-h") return { help: true };
    if (argument === "--open") {
      open = true;
      continue;
    }
    if (argument === "--verify-only") {
      verifyOnly = true;
      continue;
    }
    if (argument === "--port") {
      const value = argv[++index];
      if (!/^[0-9]+$/.test(value ?? "")) {
        throw new Error("--port requires an integer from 0..65535.");
      }
      port = Number(value);
      if (!Number.isInteger(port) || port < 0 || port > 65535) {
        throw new Error("--port requires an integer from 0..65535.");
      }
      continue;
    }
    throw new Error(`Unknown argument: ${argument}`);
  }
  if (open && verifyOnly) throw new Error("--open and --verify-only cannot be combined.");
  return { help: false, port, open, verifyOnly };
}

async function verifyAssets(webRoot) {
  for (const [file] of ASSET_TYPES.values()) {
    const target = path.join(webRoot, file);
    await fs.access(target);
    if ((await fs.stat(target)).size === 0) throw new Error(`Empty asset: ${file}`);
  }
}

async function main(argv) {
  let options;
  try {
    options = parseArguments(argv);
  } catch (error) {
    console.error(error.message);
    console.error(usage());
    return 2;
  }
  if (options.help) {
    console.log(usage());
    return 0;
  }
  if (options.verifyOnly) {
    await verifyAssets(defaultWebRoot);
    console.log("TRANSCRIPT REVIEW VERIFY: PASS");
    console.log("GUI: NOT STARTED");
    return 0;
  }

  const server = createTranscriptReviewServer({ webRoot: defaultWebRoot });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(options.port, "127.0.0.1", resolve);
  });
  const address = server.address();
  const url = `http://127.0.0.1:${address.port}/`;
  console.log(`REVIEW ID: ${server.reviewId}`);
  console.log(`TRANSCRIPT REVIEW URL: ${url}`);
  console.log("Use the page file selectors. Audio is not auto-played or uploaded.");
  console.log("Close this console window or press Ctrl+C when finished.");
  if (options.open) {
    const opener = spawn(
      process.platform === "win32" ? "cmd.exe" : "xdg-open",
      process.platform === "win32" ? ["/d", "/c", "start", "", url] : [url],
      { detached: true, stdio: "ignore", windowsHide: true },
    );
    opener.on("error", () => {});
    opener.unref();
  }
  const close = () => server.close(() => process.exit(0));
  process.once("SIGINT", close);
  process.once("SIGTERM", close);
  return null;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const code = await main(process.argv.slice(2));
  if (code !== null) process.exitCode = code;
}
