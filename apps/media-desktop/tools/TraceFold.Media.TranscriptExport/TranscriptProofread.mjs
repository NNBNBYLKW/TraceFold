#!/usr/bin/env node

import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import {
  MAX_TRANSCRIPT_INPUT_BYTES,
  normalizeTranscriptText,
  requireFreshOutput,
  validateTranscriptDocument,
  writeExclusive,
} from "./TranscriptExport.mjs";

const scriptPath = fileURLToPath(import.meta.url);
const CORRECTION_SCHEMA = "tracefold.transcript-proofreading/v1";
const CORRECTION_KEYS = new Set([
  "segmentIndex",
  "expectedStartMs",
  "expectedEndMs",
  "expectedText",
  "correctedText",
]);

function errorWithCode(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function normalizedSha256(value) {
  if (typeof value !== "string" || !/^[a-fA-F0-9]{64}$/.test(value)) {
    throw errorWithCode(
      "corrections_source_sha_invalid",
      "Corrections sourceSha256 must be a 64-character hexadecimal digest.",
    );
  }
  return value.toLowerCase();
}

async function readJsonFile(inputPath, label) {
  if (!path.isAbsolute(inputPath)) {
    throw errorWithCode(
      label === "source" ? "input_path_not_absolute" : "corrections_path_not_absolute",
      `--${label} must be an absolute path.`,
    );
  }
  let stat;
  try {
    stat = await fs.stat(inputPath);
  } catch (error) {
    throw errorWithCode(
      label === "source" ? "input_unreadable" : "corrections_unreadable",
      `The ${label} JSON cannot be read.`,
      error,
    );
  }
  if (!stat.isFile() || stat.size <= 0 || stat.size > MAX_TRANSCRIPT_INPUT_BYTES) {
    throw errorWithCode(
      label === "source" ? "input_size_invalid" : "corrections_size_invalid",
      `The ${label} JSON must be a regular file of 1..${MAX_TRANSCRIPT_INPUT_BYTES} bytes.`,
    );
  }
  let bytes;
  try {
    bytes = await fs.readFile(inputPath);
  } catch (error) {
    throw errorWithCode(
      label === "source" ? "input_unreadable" : "corrections_unreadable",
      `The ${label} JSON cannot be read.`,
      error,
    );
  }
  let value;
  try {
    value = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes));
  } catch (error) {
    throw errorWithCode(
      label === "source" ? "input_json_invalid" : "corrections_json_invalid",
      `The ${label} JSON is not valid UTF-8 JSON.`,
      error,
    );
  }
  return { bytes, sha256: sha256(bytes), value };
}

function validateCorrectionsDocument(document, sourceSha256) {
  if (
    document === null
    || typeof document !== "object"
    || Array.isArray(document)
    || document.schemaVersion !== 1
    || document.kind !== CORRECTION_SCHEMA
    || !Array.isArray(document.corrections)
  ) {
    throw errorWithCode(
      "corrections_schema_invalid",
      `Expected schemaVersion 1, kind ${CORRECTION_SCHEMA}, sourceSha256 and a corrections array.`,
    );
  }
  if (normalizedSha256(document.sourceSha256) !== sourceSha256) {
    throw errorWithCode(
      "corrections_source_mismatch",
      "Corrections belong to different source bytes.",
    );
  }
  return document.corrections;
}

export function createProofreadingTemplate(sourceDocument, sourceSha256) {
  const segments = validateTranscriptDocument(sourceDocument);
  const digest = normalizedSha256(sourceSha256);
  return {
    schemaVersion: 1,
    kind: CORRECTION_SCHEMA,
    sourceSha256: digest,
    guidance: "Edit correctedText only. Keep sourceSha256 and all expected* fields unchanged.",
    corrections: segments.map((segment, segmentIndex) => {
      const text = normalizeTranscriptText(segment.text);
      return {
        segmentIndex,
        expectedStartMs: segment.startMs,
        expectedEndMs: segment.endMs,
        expectedText: text,
        correctedText: text,
      };
    }),
  };
}

export function applyProofreading(
  sourceDocument,
  sourceSha256,
  correctionsDocument,
) {
  const sourceSegments = validateTranscriptDocument(sourceDocument);
  const sourceDigest = normalizedSha256(sourceSha256);
  const corrections = validateCorrectionsDocument(
    correctionsDocument,
    sourceDigest,
  );
  const byIndex = new Map();
  for (const [position, correction] of corrections.entries()) {
    if (
      correction === null
      || typeof correction !== "object"
      || Array.isArray(correction)
      || Object.keys(correction).some((key) => !CORRECTION_KEYS.has(key))
    ) {
      throw errorWithCode(
        "correction_shape_invalid",
        `Correction ${position} contains unsupported fields.`,
      );
    }
    if (
      !Number.isSafeInteger(correction.segmentIndex)
      || correction.segmentIndex < 0
      || correction.segmentIndex >= sourceSegments.length
      || !Number.isSafeInteger(correction.expectedStartMs)
      || !Number.isSafeInteger(correction.expectedEndMs)
      || typeof correction.expectedText !== "string"
      || typeof correction.correctedText !== "string"
    ) {
      throw errorWithCode(
        "correction_shape_invalid",
        `Correction ${position} has incomplete or invalid fields.`,
      );
    }
    if (byIndex.has(correction.segmentIndex)) {
      throw errorWithCode(
        "correction_duplicate_segment",
        `Segment ${correction.segmentIndex} has more than one correction.`,
      );
    }
    const source = sourceSegments[correction.segmentIndex];
    if (
      source.startMs !== correction.expectedStartMs
      || source.endMs !== correction.expectedEndMs
    ) {
      throw errorWithCode(
        "correction_time_mismatch",
        `Segment ${correction.segmentIndex} timing differs from the source.`,
      );
    }
    if (
      normalizeTranscriptText(source.text)
      !== normalizeTranscriptText(correction.expectedText)
    ) {
      throw errorWithCode(
        "correction_text_mismatch",
        `Segment ${correction.segmentIndex} expectedText differs from the source.`,
      );
    }
    byIndex.set(correction.segmentIndex, correction.correctedText);
  }

  let correctionsApplied = 0;
  const corrected = {
    ...sourceDocument,
    schemaVersion: 1,
    segments: sourceSegments.map((segment, segmentIndex) => {
      const replacement = byIndex.get(segmentIndex);
      if (replacement === undefined) return structuredClone(segment);
      const sourceText = normalizeTranscriptText(segment.text);
      const correctedText = normalizeTranscriptText(replacement);
      if (correctedText === sourceText) return structuredClone(segment);
      correctionsApplied += 1;
      return { ...structuredClone(segment), text: correctedText };
    }),
    proofreading: {
      sourceSha256: sourceDigest,
      correctionsApplied,
      correctionsSupplied: corrections.length,
    },
  };
  validateTranscriptDocument(corrected);
  return corrected;
}

export function serializeTranscriptDocument(document) {
  return `${JSON.stringify(document, null, 2)}\n`;
}

function usage() {
  return [
    "Usage:",
    "  node TranscriptProofread.mjs --input <absolute-source.json> --template <absolute-new-corrections.json>",
    "  node TranscriptProofread.mjs --input <absolute-source.json> --corrections <absolute-corrections.json> --output <absolute-new-corrected.json>",
    "",
    "Template mode creates one correction row per source segment. Edit only correctedText, then apply and pass the corrected JSON to TranscriptExport.mjs.",
  ].join("\n");
}

export function parseArguments(argv) {
  if (argv.length === 1 && (argv[0] === "--help" || argv[0] === "-h")) {
    return { help: true };
  }
  const allowed = new Set(["--input", "--template", "--corrections", "--output"]);
  const values = new Map();
  for (let index = 0; index < argv.length; index += 2) {
    const name = argv[index];
    const value = argv[index + 1];
    if (!allowed.has(name)) {
      throw errorWithCode("argument_unknown", `Unknown argument: ${name}`);
    }
    if (value === undefined || value.startsWith("--")) {
      throw errorWithCode("argument_value_missing", `Missing value for ${name}.`);
    }
    if (values.has(name)) {
      throw errorWithCode("argument_duplicate", `Duplicate argument: ${name}.`);
    }
    values.set(name, value);
  }
  if (!values.has("--input")) {
    throw errorWithCode("argument_required", "--input is required.");
  }
  const template = values.get("--template") ?? null;
  const corrections = values.get("--corrections") ?? null;
  const output = values.get("--output") ?? null;
  if (template !== null) {
    if (corrections !== null || output !== null) {
      throw errorWithCode("argument_mode_conflict", "Template mode does not accept --corrections or --output.");
    }
    return { help: false, mode: "template", input: values.get("--input"), template };
  }
  if (corrections === null || output === null) {
    throw errorWithCode(
      "argument_mode_incomplete",
      "Apply mode requires --corrections and --output.",
    );
  }
  return { help: false, mode: "apply", input: values.get("--input"), corrections, output };
}

const usageErrorCodes = new Set([
  "argument_unknown",
  "argument_value_missing",
  "argument_duplicate",
  "argument_required",
  "argument_mode_conflict",
  "argument_mode_incomplete",
  "input_path_not_absolute",
  "input_unreadable",
  "input_size_invalid",
  "input_json_invalid",
  "corrections_path_not_absolute",
  "corrections_unreadable",
  "corrections_size_invalid",
  "corrections_json_invalid",
  "corrections_schema_invalid",
  "corrections_source_sha_invalid",
  "corrections_source_mismatch",
  "correction_shape_invalid",
  "correction_duplicate_segment",
  "correction_time_mismatch",
  "correction_text_mismatch",
  "transcript_schema_invalid",
  "transcript_segment_invalid",
  "invalid_time_range",
  "segments_out_of_order",
  "output_path_not_absolute",
  "output_parent_missing",
  "output_parent_not_directory",
  "output_exists",
]);

async function main(argv) {
  let options;
  try {
    options = parseArguments(argv);
  } catch (error) {
    console.error(JSON.stringify({ status: "error", code: error.code, message: error.message }));
    console.error(usage());
    return 2;
  }
  if (options.help) {
    console.log(usage());
    return 0;
  }

  try {
    const outputPath = options.mode === "template" ? options.template : options.output;
    await requireFreshOutput(outputPath);
    const source = await readJsonFile(options.input, "source");
    if (options.mode === "template") {
      const template = createProofreadingTemplate(source.value, source.sha256);
      await writeExclusive(outputPath, serializeTranscriptDocument(template));
      console.log(JSON.stringify({
        status: "ok",
        mode: "template",
        output: path.resolve(outputPath),
        sourceSha256: source.sha256,
        segments: template.corrections.length,
      }));
      return 0;
    }
    const corrections = await readJsonFile(options.corrections, "corrections");
    const corrected = applyProofreading(
      source.value,
      source.sha256,
      corrections.value,
    );
    await writeExclusive(outputPath, serializeTranscriptDocument(corrected));
    console.log(JSON.stringify({
      status: "ok",
      mode: "apply",
      output: path.resolve(outputPath),
      sourceSha256: source.sha256,
      outputSha256: sha256(Buffer.from(serializeTranscriptDocument(corrected), "utf8")),
      correctionsApplied: corrected.proofreading.correctionsApplied,
    }));
    return 0;
  } catch (error) {
    console.error(JSON.stringify({
      status: "error",
      code: error.code ?? "transcript_proofread_failed",
      message: error.message,
    }));
    return usageErrorCodes.has(error.code) ? 2 : 3;
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === scriptPath) {
  process.exitCode = await main(process.argv.slice(2));
}
