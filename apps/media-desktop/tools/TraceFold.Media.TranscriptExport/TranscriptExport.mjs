#!/usr/bin/env node

import { randomUUID } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

export const MAX_TRANSCRIPT_INPUT_BYTES = 16 * 1024 * 1024;
const scriptPath = fileURLToPath(import.meta.url);

function errorWithCode(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

export function normalizeTranscriptText(value) {
  const normalized = value
    .replaceAll("\r\n", "\n")
    .replaceAll("\r", "\n");
  let start = 0;
  while (start < normalized.length) {
    const newline = normalized.indexOf("\n", start);
    const lineEnd = newline === -1 ? normalized.length : newline;
    if (normalized.slice(start, lineEnd).trim().length > 0) break;
    if (newline === -1) return "";
    start = newline + 1;
  }

  let end = normalized.length;
  while (end > start) {
    const newline = normalized.lastIndexOf("\n", end - 1);
    const lineStart = newline === -1 ? 0 : newline + 1;
    if (normalized.slice(lineStart, end).trim().length > 0) break;
    end = newline === -1 ? 0 : newline;
  }
  return normalized.slice(start, end);
}

function escapeSubtitleMarkup(value) {
  return value
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;");
}

function compactSubtitleLines(value) {
  return value
    .split("\n")
    .filter((line) => line.trim().length > 0)
    .map((line) => line.trimEnd())
    .join("\n");
}

function timestamp(totalMilliseconds, decimalSeparator) {
  const hours = Math.floor(totalMilliseconds / 3_600_000);
  const minutes = Math.floor(totalMilliseconds / 60_000) % 60;
  const seconds = Math.floor(totalMilliseconds / 1_000) % 60;
  const milliseconds = totalMilliseconds % 1_000;
  return [
    String(hours).padStart(2, "0"),
    String(minutes).padStart(2, "0"),
    `${String(seconds).padStart(2, "0")}${decimalSeparator}${String(milliseconds).padStart(3, "0")}`,
  ].join(":");
}

export function validateTranscriptDocument(document) {
  if (
    document === null
    || typeof document !== "object"
    || Array.isArray(document)
    || document.schemaVersion !== 1
    || !Array.isArray(document.segments)
  ) {
    throw errorWithCode(
      "transcript_schema_invalid",
      "Expected schemaVersion 1 and a segments array.",
    );
  }

  let previousStart = -1;
  const normalized = [];
  for (const [index, segment] of document.segments.entries()) {
    if (
      segment === null
      || typeof segment !== "object"
      || !Number.isSafeInteger(segment.startMs)
      || !Number.isSafeInteger(segment.endMs)
      || typeof segment.text !== "string"
    ) {
      throw errorWithCode(
        "transcript_segment_invalid",
        `Segment ${index} requires integer startMs/endMs and string text.`,
      );
    }
    if (segment.startMs < 0 || segment.endMs <= segment.startMs) {
      throw errorWithCode(
        "invalid_time_range",
        `Segment ${index} requires 0 <= startMs < endMs.`,
      );
    }
    if (segment.startMs < previousStart) {
      throw errorWithCode(
        "segments_out_of_order",
        `Segment ${index} starts before the preceding segment.`,
      );
    }
    previousStart = segment.startMs;
  }
  return document.segments;
}

export function normalizeTranscript(document) {
  const normalized = [];
  for (const segment of validateTranscriptDocument(document)) {
    const text = normalizeTranscriptText(segment.text);
    if (text.length > 0) {
      normalized.push({
        startMs: segment.startMs,
        endMs: segment.endMs,
        text,
      });
    }
  }
  return normalized;
}

export function renderTranscript(segments, format) {
  if (format === "txt") {
    return segments
      .map(
        (segment) =>
          `[${timestamp(segment.startMs, ".")} --> ${timestamp(segment.endMs, ".")}]\n${segment.text}\n`,
      )
      .join("\n");
  }
  if (format === "srt") {
    return segments
      .map(
        (segment, index) =>
          `${index + 1}\n${timestamp(segment.startMs, ",")} --> ${timestamp(segment.endMs, ",")}\n${escapeSubtitleMarkup(compactSubtitleLines(segment.text))}\n`,
      )
      .join("\n");
  }
  if (format === "vtt") {
    const cues = segments
      .map(
        (segment) =>
          `${timestamp(segment.startMs, ".")} --> ${timestamp(segment.endMs, ".")}\n${escapeSubtitleMarkup(compactSubtitleLines(segment.text))}\n`,
      )
      .join("\n");
    return `WEBVTT\n\n${cues}`;
  }
  throw errorWithCode("format_invalid", "--format must be txt, srt or vtt.");
}

async function readInput(inputPath) {
  if (!path.isAbsolute(inputPath)) {
    throw errorWithCode("input_path_not_absolute", "--input must be an absolute path.");
  }
  let stat;
  try {
    stat = await fs.stat(inputPath);
  } catch (error) {
    throw errorWithCode("input_unreadable", "The selected transcript JSON cannot be read.", error);
  }
  if (!stat.isFile() || stat.size <= 0 || stat.size > MAX_TRANSCRIPT_INPUT_BYTES) {
    throw errorWithCode(
      "input_size_invalid",
      `The transcript JSON must be a regular file of 1..${MAX_TRANSCRIPT_INPUT_BYTES} bytes.`,
    );
  }
  let parsed;
  try {
    parsed = JSON.parse(await fs.readFile(inputPath, "utf8"));
  } catch (error) {
    throw errorWithCode("input_json_invalid", "The transcript JSON is not valid UTF-8 JSON.", error);
  }
  return normalizeTranscript(parsed);
}

export async function requireFreshOutput(outputPath) {
  if (!path.isAbsolute(outputPath)) {
    throw errorWithCode("output_path_not_absolute", "--output must be an absolute path.");
  }
  let parent;
  try {
    parent = await fs.stat(path.dirname(outputPath));
  } catch (error) {
    throw errorWithCode("output_parent_missing", "The output parent directory must exist.", error);
  }
  if (!parent.isDirectory()) {
    throw errorWithCode("output_parent_not_directory", "The output parent must be a directory.");
  }
  try {
    await fs.lstat(outputPath);
    throw errorWithCode("output_exists", "Refusing to overwrite an existing output path.");
  } catch (error) {
    if (error.code !== "ENOENT") throw error;
  }
}

export async function writeExclusive(outputPath, text) {
  const temporaryPath = path.join(
    path.dirname(outputPath),
    `.${path.basename(outputPath)}.${process.pid}.${randomUUID()}.tmp`,
  );
  let handle = null;
  let temporaryCreated = false;
  try {
    handle = await fs.open(temporaryPath, "wx", 0o600);
    temporaryCreated = true;
    await handle.writeFile(text, "utf8");
    await handle.sync();
    await handle.close();
    handle = null;
    try {
      await fs.link(temporaryPath, outputPath);
    } catch (error) {
      if (error.code === "EEXIST") {
        throw errorWithCode("output_exists", "Refusing to overwrite an existing output path.", error);
      }
      throw errorWithCode("output_write_failed", "The output file could not be created safely.", error);
    }
  } catch (error) {
    if (error.code === "output_exists" || error.code === "output_write_failed") throw error;
    throw errorWithCode("output_write_failed", "The output file could not be created safely.", error);
  } finally {
    if (handle) {
      const ownedHandle = handle;
      handle = null;
      await ownedHandle.close().catch(() => {});
    }
    if (temporaryCreated) await fs.unlink(temporaryPath).catch(() => {});
  }
}

function usage() {
  return [
    "Usage:",
    "  node TranscriptExport.mjs --input <absolute-segments.json> --format <txt|srt|vtt> [--output <absolute-new-file>]",
    "",
    "Input schema: { schemaVersion: 1, segments: [{ startMs, endMs, text }] }. Empty text segments are skipped.",
  ].join("\n");
}

export function parseArguments(argv) {
  if (argv.length === 1 && (argv[0] === "--help" || argv[0] === "-h")) {
    return { help: true };
  }
  const allowed = new Set(["--input", "--format", "--output"]);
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
      throw errorWithCode("argument_duplicate", `Duplicate argument: ${name}`);
    }
    values.set(name, value);
  }
  if (!values.has("--input") || !values.has("--format")) {
    throw errorWithCode("argument_required", "--input and --format are required.");
  }
  return {
    help: false,
    input: values.get("--input"),
    format: values.get("--format"),
    output: values.get("--output") ?? null,
  };
}

const usageErrorCodes = new Set([
  "argument_unknown",
  "argument_value_missing",
  "argument_duplicate",
  "argument_required",
  "input_path_not_absolute",
  "input_unreadable",
  "input_size_invalid",
  "input_json_invalid",
  "transcript_schema_invalid",
  "transcript_segment_invalid",
  "invalid_time_range",
  "segments_out_of_order",
  "format_invalid",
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
    if (options.output) await requireFreshOutput(options.output);
    const segments = await readInput(options.input);
    const rendered = renderTranscript(segments, options.format);
    if (options.output) {
      await writeExclusive(options.output, rendered);
      console.log(
        JSON.stringify({
          status: "ok",
          output: path.resolve(options.output),
          format: options.format,
          segments: segments.length,
        }),
      );
    } else {
      process.stdout.write(rendered);
    }
    return 0;
  } catch (error) {
    console.error(
      JSON.stringify({
        status: "error",
        code: error.code ?? "transcript_export_failed",
        message: error.message,
      }),
    );
    return usageErrorCodes.has(error.code) ? 2 : 3;
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === scriptPath) {
  process.exitCode = await main(process.argv.slice(2));
}
