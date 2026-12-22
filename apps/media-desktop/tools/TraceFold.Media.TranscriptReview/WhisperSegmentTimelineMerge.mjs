#!/usr/bin/env node

import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import {
  MAX_TRANSCRIPT_INPUT_BYTES,
  requireFreshOutput,
  validateTranscriptDocument,
  writeExclusive,
} from "../TraceFold.Media.TranscriptExport/TranscriptExport.mjs";
import { serializeTranscriptDocument } from "../TraceFold.Media.TranscriptExport/TranscriptProofread.mjs";
import { normalizeWhisperTranscript } from "./WhisperTranscriptImport.mjs";

export const MERGE_MANIFEST_KIND =
  "tracefold.whisper-segment-merge-manifest/v1";
export const SIMPLE_MERGE_INPUT_KIND =
  "tracefold.whisper-segment-merge-simple/v1";
export const MERGED_TIMELINE_KIND =
  "whisper.cpp-segment-timeline/v1";

export const MAX_MERGE_MANIFEST_BYTES = 1024 * 1024;
export const MAX_MERGE_CHUNKS = 512;
export const MAX_MERGED_SEGMENTS = 100_000;

const scriptPath = fileURLToPath(import.meta.url);
const TOP_LEVEL_KEYS = new Set([
  "schemaVersion",
  "kind",
  "mappingSource",
  "orderingPolicy",
  "overlapPolicy",
  "gapPolicy",
  "translatePolicy",
  "audio",
  "chunks",
]);
const AUDIO_KEYS = new Set([
  "path",
  "lengthBytes",
  "sha256",
  "durationMs",
  "durationEvidence",
]);
const CHUNK_KEYS = new Set([
  "path",
  "inputBytes",
  "inputSha256",
  "offsetMs",
  "lengthMs",
  "sourceAudioLengthBytes",
  "sourceAudioSha256",
]);
const SIMPLE_TOP_LEVEL_KEYS = new Set([
  "schemaVersion",
  "kind",
  "audioPath",
  "audioDurationMs",
  "chunks",
]);
const SIMPLE_CHUNK_KEYS = new Set([
  "path",
  "offsetMs",
  "lengthMs",
]);

function errorWithCode(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function normalizedSha256(value, code, label) {
  if (typeof value !== "string" || !/^[a-fA-F0-9]{64}$/u.test(value)) {
    throw errorWithCode(
      code,
      `${label} must be a 64-character hexadecimal SHA-256 digest.`,
    );
  }
  return value.toLowerCase();
}

function assertPlainObject(value, code, label) {
  if (
    value === null
    || typeof value !== "object"
    || Array.isArray(value)
  ) {
    throw errorWithCode(code, `${label} must be a JSON object.`);
  }
}

function assertExactKeys(value, allowedKeys, code, label) {
  const unknown = Object.keys(value).find((key) => !allowedKeys.has(key));
  if (unknown !== undefined) {
    throw errorWithCode(
      code,
      `${label} contains unsupported field "${unknown}".`,
    );
  }
}

function absolutePath(value, code, label) {
  if (typeof value !== "string" || !path.isAbsolute(value)) {
    throw errorWithCode(code, `${label} must be an explicit absolute path.`);
  }
  return path.resolve(value);
}

function positiveSafeInteger(value, code, label) {
  if (!Number.isSafeInteger(value) || value <= 0) {
    throw errorWithCode(code, `${label} must be a positive safe integer.`);
  }
  return value;
}

function nonNegativeSafeInteger(value, code, label) {
  if (!Number.isSafeInteger(value) || value < 0) {
    throw errorWithCode(
      code,
      `${label} must be a non-negative safe integer.`,
    );
  }
  return value;
}

function pathIdentity(inputPath) {
  const resolved = path.resolve(inputPath);
  return process.platform === "win32" ? resolved.toLowerCase() : resolved;
}

function decodeJson(bytes, code, label) {
  let value;
  try {
    value = JSON.parse(
      new TextDecoder("utf-8", { fatal: true }).decode(bytes),
    );
  } catch (cause) {
    throw errorWithCode(code, `${label} is not valid UTF-8 JSON.`, cause);
  }
  return value;
}

async function readRegularFileBytes(
  inputPath,
  {
    maximumBytes,
    unreadableCode,
    regularFileCode,
    sizeCode,
    changedCode,
  },
) {
  let handle;
  try {
    handle = await fs.open(inputPath, "r");
  } catch (cause) {
    throw errorWithCode(
      unreadableCode,
      "The declared local file cannot be opened for reading.",
      cause,
    );
  }
  try {
    const stat = await handle.stat();
    if (!stat.isFile()) {
      throw errorWithCode(
        regularFileCode,
        "The declared local path must resolve to a regular file.",
      );
    }
    if (
      !Number.isSafeInteger(stat.size)
      || stat.size <= 0
      || (maximumBytes !== null && stat.size > maximumBytes)
    ) {
      throw errorWithCode(
        sizeCode,
        maximumBytes === null
          ? "The declared local file must contain at least one byte."
          : `The declared local file must contain 1..${maximumBytes} bytes.`,
      );
    }

    const bytes = Buffer.alloc(stat.size);
    let position = 0;
    while (position < bytes.length) {
      const { bytesRead } = await handle.read(
        bytes,
        position,
        bytes.length - position,
        position,
      );
      if (bytesRead === 0) {
        throw errorWithCode(
          changedCode,
          "The declared local file changed while it was being read.",
        );
      }
      position += bytesRead;
    }
    const after = await handle.stat();
    if (after.size !== stat.size || after.mtimeMs !== stat.mtimeMs) {
      throw errorWithCode(
        changedCode,
        "The declared local file changed while it was being read.",
      );
    }
    return { bytes, stat };
  } finally {
    await handle.close().catch(() => {});
  }
}

async function hashRegularFile(inputPath, expectedLengthBytes) {
  let handle;
  try {
    handle = await fs.open(inputPath, "r");
  } catch (cause) {
    throw errorWithCode(
      "audio_unreadable",
      "The declared original audio file cannot be opened for reading.",
      cause,
    );
  }
  try {
    const stat = await handle.stat();
    if (!stat.isFile()) {
      throw errorWithCode(
        "audio_not_regular_file",
        "The declared original audio path must resolve to a regular file.",
      );
    }
    if (!Number.isSafeInteger(stat.size) || stat.size <= 0) {
      throw errorWithCode(
        "audio_size_invalid",
        "The declared original audio file must contain at least one byte.",
      );
    }
    if (
      expectedLengthBytes !== null
      && stat.size !== expectedLengthBytes
    ) {
      throw errorWithCode(
        "audio_length_mismatch",
        "The original audio byte length differs from the manifest.",
      );
    }

    const digest = createHash("sha256");
    const buffer = Buffer.allocUnsafe(1024 * 1024);
    let position = 0;
    while (position < stat.size) {
      const { bytesRead } = await handle.read(
        buffer,
        0,
        Math.min(buffer.length, stat.size - position),
        position,
      );
      if (bytesRead === 0) {
        throw errorWithCode(
          "audio_changed_during_read",
          "The original audio changed while its identity was being checked.",
        );
      }
      digest.update(buffer.subarray(0, bytesRead));
      position += bytesRead;
    }
    const after = await handle.stat();
    if (after.size !== stat.size || after.mtimeMs !== stat.mtimeMs) {
      throw errorWithCode(
        "audio_changed_during_read",
        "The original audio changed while its identity was being checked.",
      );
    }
    return {
      lengthBytes: stat.size,
      sha256: digest.digest("hex"),
    };
  } finally {
    await handle.close().catch(() => {});
  }
}

export function validateMergeManifest(document) {
  assertPlainObject(
    document,
    "merge_manifest_schema_invalid",
    "Merge manifest",
  );
  assertExactKeys(
    document,
    TOP_LEVEL_KEYS,
    "merge_manifest_field_unknown",
    "Merge manifest",
  );
  if (
    document.schemaVersion !== 1
    || document.kind !== MERGE_MANIFEST_KIND
  ) {
    throw errorWithCode(
      "merge_manifest_schema_invalid",
      `Expected schemaVersion 1 and kind ${MERGE_MANIFEST_KIND}.`,
    );
  }
  if (document.mappingSource !== "operator-declared") {
    throw errorWithCode(
      "merge_mapping_source_invalid",
      "mappingSource must be operator-declared; this tool cannot prove acoustic chunk provenance.",
    );
  }
  if (document.orderingPolicy !== "sort-by-offset") {
    throw errorWithCode(
      "merge_ordering_policy_invalid",
      "orderingPolicy must be sort-by-offset.",
    );
  }
  if (document.overlapPolicy !== "reject") {
    throw errorWithCode(
      "merge_overlap_policy_invalid",
      "overlapPolicy must be reject.",
    );
  }
  if (document.gapPolicy !== "allow") {
    throw errorWithCode(
      "merge_gap_policy_invalid",
      "gapPolicy must be allow.",
    );
  }
  if (document.translatePolicy !== "reject") {
    throw errorWithCode(
      "merge_translate_policy_invalid",
      "translatePolicy must be reject.",
    );
  }

  assertPlainObject(
    document.audio,
    "merge_audio_invalid",
    "Merge manifest audio",
  );
  assertExactKeys(
    document.audio,
    AUDIO_KEYS,
    "merge_audio_field_unknown",
    "Merge manifest audio",
  );
  const audio = {
    path: absolutePath(
      document.audio.path,
      "merge_audio_path_invalid",
      "audio.path",
    ),
    lengthBytes: positiveSafeInteger(
      document.audio.lengthBytes,
      "merge_audio_length_invalid",
      "audio.lengthBytes",
    ),
    sha256: normalizedSha256(
      document.audio.sha256,
      "merge_audio_sha_invalid",
      "audio.sha256",
    ),
    durationMs: positiveSafeInteger(
      document.audio.durationMs,
      "merge_audio_duration_invalid",
      "audio.durationMs",
    ),
    durationEvidence: document.audio.durationEvidence,
  };
  if (audio.durationEvidence !== "operator-declared") {
    throw errorWithCode(
      "merge_audio_duration_evidence_invalid",
      "audio.durationEvidence must be operator-declared.",
    );
  }

  if (
    !Array.isArray(document.chunks)
    || document.chunks.length === 0
    || document.chunks.length > MAX_MERGE_CHUNKS
  ) {
    throw errorWithCode(
      "merge_chunks_invalid",
      `chunks must contain 1..${MAX_MERGE_CHUNKS} entries.`,
    );
  }

  const chunks = document.chunks.map((entry, manifestIndex) => {
    assertPlainObject(
      entry,
      "merge_chunk_invalid",
      `chunks[${manifestIndex}]`,
    );
    assertExactKeys(
      entry,
      CHUNK_KEYS,
      "merge_chunk_field_unknown",
      `chunks[${manifestIndex}]`,
    );
    const chunk = {
      manifestIndex,
      path: absolutePath(
        entry.path,
        "merge_chunk_path_invalid",
        `chunks[${manifestIndex}].path`,
      ),
      inputBytes: positiveSafeInteger(
        entry.inputBytes,
        "merge_chunk_input_length_invalid",
        `chunks[${manifestIndex}].inputBytes`,
      ),
      inputSha256: normalizedSha256(
        entry.inputSha256,
        "merge_chunk_input_sha_invalid",
        `chunks[${manifestIndex}].inputSha256`,
      ),
      offsetMs: nonNegativeSafeInteger(
        entry.offsetMs,
        "merge_chunk_offset_invalid",
        `chunks[${manifestIndex}].offsetMs`,
      ),
      lengthMs: positiveSafeInteger(
        entry.lengthMs,
        "merge_chunk_length_invalid",
        `chunks[${manifestIndex}].lengthMs`,
      ),
      sourceAudioLengthBytes: positiveSafeInteger(
        entry.sourceAudioLengthBytes,
        "merge_chunk_source_audio_length_invalid",
        `chunks[${manifestIndex}].sourceAudioLengthBytes`,
      ),
      sourceAudioSha256: normalizedSha256(
        entry.sourceAudioSha256,
        "merge_chunk_source_audio_sha_invalid",
        `chunks[${manifestIndex}].sourceAudioSha256`,
      ),
    };
    if (chunk.inputBytes > MAX_TRANSCRIPT_INPUT_BYTES) {
      throw errorWithCode(
        "merge_chunk_input_length_invalid",
        `chunks[${manifestIndex}].inputBytes exceeds the review input limit.`,
      );
    }
    if (
      chunk.sourceAudioLengthBytes !== audio.lengthBytes
      || chunk.sourceAudioSha256 !== audio.sha256
    ) {
      throw errorWithCode(
        "merge_chunk_source_audio_mismatch",
        `chunks[${manifestIndex}] declares a different source audio identity.`,
      );
    }
    const endMs = chunk.offsetMs + chunk.lengthMs;
    if (!Number.isSafeInteger(endMs) || endMs > audio.durationMs) {
      throw errorWithCode(
        "merge_chunk_timeline_invalid",
        `chunks[${manifestIndex}] exceeds the declared original-audio timeline.`,
      );
    }
    return chunk;
  });

  const pathSeen = new Set();
  for (const chunk of chunks) {
    const identity = pathIdentity(chunk.path);
    if (pathSeen.has(identity)) {
      throw errorWithCode(
        "merge_chunk_path_duplicate",
        "The same chunk input path is declared more than once.",
      );
    }
    pathSeen.add(identity);
  }

  chunks.sort(
    (left, right) =>
      left.offsetMs - right.offsetMs
      || left.manifestIndex - right.manifestIndex,
  );
  for (let index = 1; index < chunks.length; index += 1) {
    const previous = chunks[index - 1];
    const current = chunks[index];
    if (current.offsetMs < previous.offsetMs + previous.lengthMs) {
      throw errorWithCode(
        "merge_chunk_timeline_overlap",
        "Chunk intervals overlap; this version only supports gap-preserving non-overlapping chunks.",
      );
    }
  }

  return { audio, chunks };
}

export function validateSimpleMergeInput(document) {
  assertPlainObject(
    document,
    "simple_input_schema_invalid",
    "Simple merge input",
  );
  assertExactKeys(
    document,
    SIMPLE_TOP_LEVEL_KEYS,
    "simple_input_field_unknown",
    "Simple merge input",
  );
  if (
    document.schemaVersion !== 1
    || document.kind !== SIMPLE_MERGE_INPUT_KIND
  ) {
    throw errorWithCode(
      "simple_input_schema_invalid",
      `Expected schemaVersion 1 and kind ${SIMPLE_MERGE_INPUT_KIND}.`,
    );
  }
  const audio = {
    path: absolutePath(
      document.audioPath,
      "simple_audio_path_invalid",
      "audioPath",
    ),
    lengthBytes: null,
    sha256: null,
    durationMs: positiveSafeInteger(
      document.audioDurationMs,
      "simple_audio_duration_invalid",
      "audioDurationMs",
    ),
    durationEvidence: "operator-declared",
  };
  if (
    !Array.isArray(document.chunks)
    || document.chunks.length === 0
    || document.chunks.length > MAX_MERGE_CHUNKS
  ) {
    throw errorWithCode(
      "simple_chunks_invalid",
      `chunks must contain 1..${MAX_MERGE_CHUNKS} entries.`,
    );
  }
  const chunks = document.chunks.map((entry, manifestIndex) => {
    assertPlainObject(
      entry,
      "simple_chunk_invalid",
      `chunks[${manifestIndex}]`,
    );
    assertExactKeys(
      entry,
      SIMPLE_CHUNK_KEYS,
      "simple_chunk_field_unknown",
      `chunks[${manifestIndex}]`,
    );
    const chunk = {
      manifestIndex,
      path: absolutePath(
        entry.path,
        "simple_chunk_path_invalid",
        `chunks[${manifestIndex}].path`,
      ),
      inputBytes: null,
      inputSha256: null,
      offsetMs: nonNegativeSafeInteger(
        entry.offsetMs,
        "simple_chunk_offset_invalid",
        `chunks[${manifestIndex}].offsetMs`,
      ),
      lengthMs: positiveSafeInteger(
        entry.lengthMs,
        "simple_chunk_length_invalid",
        `chunks[${manifestIndex}].lengthMs`,
      ),
      sourceAudioLengthBytes: null,
      sourceAudioSha256: null,
    };
    const endMs = chunk.offsetMs + chunk.lengthMs;
    if (
      !Number.isSafeInteger(endMs)
      || endMs > audio.durationMs
    ) {
      throw errorWithCode(
        "simple_chunk_timeline_invalid",
        `chunks[${manifestIndex}] exceeds the declared original-audio timeline.`,
      );
    }
    return chunk;
  });

  const pathSeen = new Set();
  for (const chunk of chunks) {
    const identity = pathIdentity(chunk.path);
    if (pathSeen.has(identity)) {
      throw errorWithCode(
        "simple_chunk_path_duplicate",
        "The same chunk input path is declared more than once.",
      );
    }
    pathSeen.add(identity);
  }
  chunks.sort(
    (left, right) =>
      left.offsetMs - right.offsetMs
      || left.manifestIndex - right.manifestIndex,
  );
  for (let index = 1; index < chunks.length; index += 1) {
    const previous = chunks[index - 1];
    const current = chunks[index];
    if (current.offsetMs < previous.offsetMs + previous.lengthMs) {
      throw errorWithCode(
        "simple_chunk_timeline_overlap",
        "Chunk intervals overlap; this version only supports gap-preserving non-overlapping chunks.",
      );
    }
  }
  return { audio, chunks };
}

function resolveMergeLimits(options = {}) {
  const maxOutputBytes = options.maxOutputBytes
    ?? MAX_TRANSCRIPT_INPUT_BYTES;
  const maxSegments = options.maxSegments ?? MAX_MERGED_SEGMENTS;
  if (
    !Number.isSafeInteger(maxOutputBytes)
    || maxOutputBytes <= 0
    || maxOutputBytes > MAX_TRANSCRIPT_INPUT_BYTES
    || !Number.isSafeInteger(maxSegments)
    || maxSegments <= 0
    || maxSegments > MAX_MERGED_SEGMENTS
  ) {
    throw errorWithCode(
      "merge_limit_invalid",
      "Merge limits must be positive integers no greater than the production bounds.",
    );
  }
  return {
    maxOutputBytes,
    maxSegments,
  };
}

function serializedSegmentArrayBytes(segment, isFirst) {
  const serialized = [
    "    {",
    `      "startMs": ${JSON.stringify(segment.startMs)},`,
    `      "endMs": ${JSON.stringify(segment.endMs)},`,
    `      "text": ${JSON.stringify(segment.text)}`,
    "    }",
  ].join("\n");
  return Buffer.byteLength(
    `${isFirst ? "" : ",\n"}${serialized}`,
    "utf8",
  );
}

async function mergeValidatedManifest(
  manifest,
  {
    inputKind,
    inputSha256,
    inputPath,
    options,
  },
) {
  const limits = resolveMergeLimits(options);
  const audioIdentity = await hashRegularFile(
    manifest.audio.path,
    manifest.audio.lengthBytes,
  );
  if (
    manifest.audio.sha256 !== null
    && audioIdentity.sha256 !== manifest.audio.sha256
  ) {
    throw errorWithCode(
      "audio_identity_mismatch",
      "The original audio SHA-256 differs from the merge input.",
    );
  }

  const mergedSegments = [];
  const chunkFacts = [];
  let accumulatedSegmentBytes = 0;
  for (const chunk of manifest.chunks) {
    const input = await readRegularFileBytes(
      chunk.path,
      {
        maximumBytes: MAX_TRANSCRIPT_INPUT_BYTES,
        unreadableCode: "chunk_input_unreadable",
        regularFileCode: "chunk_input_not_regular_file",
        sizeCode: "chunk_input_size_invalid",
        changedCode: "chunk_input_changed_during_read",
      },
    );
    if (
      chunk.inputBytes !== null
      && input.bytes.length !== chunk.inputBytes
    ) {
      throw errorWithCode(
        "chunk_input_length_mismatch",
        "A whisper.cpp result byte length differs from the strict manifest.",
      );
    }
    const chunkInputSha256 = sha256(input.bytes);
    if (
      chunk.inputSha256 !== null
      && chunkInputSha256 !== chunk.inputSha256
    ) {
      throw errorWithCode(
        "chunk_input_identity_mismatch",
        "A whisper.cpp result SHA-256 differs from the strict manifest.",
      );
    }
    const whisperDocument = decodeJson(
      input.bytes,
      "chunk_json_invalid",
      "A whisper.cpp result",
    );
    const normalized = normalizeWhisperTranscript(
      whisperDocument,
      chunkInputSha256,
    );
    for (const [segmentIndex, segment] of normalized.segments.entries()) {
      if (segment.endMs > chunk.lengthMs) {
        throw errorWithCode(
          "chunk_segment_outside_range",
          `Chunk ${chunk.manifestIndex} segment ${segmentIndex} exceeds the declared local chunk length.`,
        );
      }
      const startMs = chunk.offsetMs + segment.startMs;
      const endMs = chunk.offsetMs + segment.endMs;
      if (
        !Number.isSafeInteger(startMs)
        || !Number.isSafeInteger(endMs)
        || endMs > manifest.audio.durationMs
      ) {
        throw errorWithCode(
          "merged_segment_timeline_invalid",
          `Chunk ${chunk.manifestIndex} segment ${segmentIndex} cannot be mapped onto the original timeline.`,
        );
      }
      if (mergedSegments.length >= limits.maxSegments) {
        throw errorWithCode(
          "merged_segment_count_exceeded",
          `The merged transcript exceeds the ${limits.maxSegments}-segment bound.`,
        );
      }
      const mappedSegment = { startMs, endMs, text: segment.text };
      const serializedSegmentBytes = serializedSegmentArrayBytes(
        mappedSegment,
        mergedSegments.length === 0,
      );
      if (
        accumulatedSegmentBytes
          + serializedSegmentBytes
          > limits.maxOutputBytes
      ) {
        throw errorWithCode(
          "merged_output_too_large",
          `The merged transcript exceeds the ${limits.maxOutputBytes}-byte bound while accumulating segments.`,
        );
      }
      accumulatedSegmentBytes += serializedSegmentBytes;
      mergedSegments.push(mappedSegment);
    }
    chunkFacts.push({
      manifestIndex: chunk.manifestIndex,
      inputBytes: input.bytes.length,
      inputSha256: chunkInputSha256,
      offsetMs: chunk.offsetMs,
      lengthMs: chunk.lengthMs,
      segmentCount: normalized.segments.length,
    });
  }

  const merged = {
    schemaVersion: 1,
    segments: mergedSegments,
    import: {
      kind: MERGED_TIMELINE_KIND,
      textLanguage: "source",
      mappingSource: "operator-declared",
      mergeInput: {
        kind: inputKind,
        sha256: inputSha256,
      },
      audio: {
        lengthBytes: audioIdentity.lengthBytes,
        sha256: audioIdentity.sha256,
        durationMs: manifest.audio.durationMs,
        durationEvidence: manifest.audio.durationEvidence,
      },
      timeline: {
        orderingPolicy: "sort-by-offset",
        overlapPolicy: "reject",
        gapPolicy: "allow",
        translatePolicy: "reject",
      },
      chunks: chunkFacts,
    },
  };
  validateTranscriptDocument(merged);

  const serialized = Buffer.from(
    serializeTranscriptDocument(merged),
    "utf8",
  );
  if (serialized.length > limits.maxOutputBytes) {
    throw errorWithCode(
      "merged_output_too_large",
      `The merged schemaVersion:1 JSON exceeds ${limits.maxOutputBytes} bytes.`,
    );
  }
  return {
    document: merged,
    bytes: serialized,
    inputPath,
    inputKind,
    inputSha256,
    audioSha256: audioIdentity.sha256,
    chunkCount: chunkFacts.length,
  };
}

export async function mergeWhisperSegmentTimeline(
  manifestPath,
  options = {},
) {
  const resolvedManifestPath = absolutePath(
    manifestPath,
    "manifest_path_not_absolute",
    "--manifest",
  );
  const manifestFile = await readRegularFileBytes(
    resolvedManifestPath,
    {
      maximumBytes: MAX_MERGE_MANIFEST_BYTES,
      unreadableCode: "manifest_unreadable",
      regularFileCode: "manifest_not_regular_file",
      sizeCode: "manifest_size_invalid",
      changedCode: "manifest_changed_during_read",
    },
  );
  const manifestSha256 = sha256(manifestFile.bytes);
  const manifestDocument = decodeJson(
    manifestFile.bytes,
    "manifest_json_invalid",
    "Merge manifest",
  );
  return mergeValidatedManifest(
    validateMergeManifest(manifestDocument),
    {
      inputKind: "strict-manifest",
      inputSha256: manifestSha256,
      inputPath: resolvedManifestPath,
      options,
    },
  );
}

export async function mergeWhisperSegmentTimelineFromSimpleInput(
  simpleInputPath,
  options = {},
) {
  const resolvedInputPath = absolutePath(
    simpleInputPath,
    "simple_input_path_not_absolute",
    "--simple-manifest",
  );
  const inputFile = await readRegularFileBytes(
    resolvedInputPath,
    {
      maximumBytes: MAX_MERGE_MANIFEST_BYTES,
      unreadableCode: "simple_input_unreadable",
      regularFileCode: "simple_input_not_regular_file",
      sizeCode: "simple_input_size_invalid",
      changedCode: "simple_input_changed_during_read",
    },
  );
  const inputSha256 = sha256(inputFile.bytes);
  const inputDocument = decodeJson(
    inputFile.bytes,
    "simple_input_json_invalid",
    "Simple merge input",
  );
  return mergeValidatedManifest(
    validateSimpleMergeInput(inputDocument),
    {
      inputKind: "simple-manifest",
      inputSha256,
      inputPath: resolvedInputPath,
      options,
    },
  );
}

function usage() {
  return [
    "Usage:",
    "  node WhisperSegmentTimelineMerge.mjs --simple-manifest <absolute-simple.json> --output <absolute-new-segments.json>",
    "  node WhisperSegmentTimelineMerge.mjs --manifest <absolute-strict-manifest.json> --output <absolute-new-segments.json>",
    "",
    "Simple mode takes only explicit paths, total audio duration, and each chunk offset/length; it computes local SHA-256 and byte identities.",
    "Strict mode also requires every audio/chunk byte length and SHA-256 pin to be supplied and verified.",
    "This tool preserves declared gaps, rejects overlapping chunks and translated output, and cannot prove acoustic provenance.",
  ].join("\n");
}

export function parseArguments(argv) {
  if (argv.length === 1 && (argv[0] === "--help" || argv[0] === "-h")) {
    return { help: true };
  }
  const allowed = new Set([
    "--simple-manifest",
    "--manifest",
    "--output",
  ]);
  const values = new Map();
  for (let index = 0; index < argv.length; index += 2) {
    const name = argv[index];
    const value = argv[index + 1];
    if (!allowed.has(name)) {
      throw errorWithCode("argument_unknown", `Unknown argument: ${name}`);
    }
    if (value === undefined || value.startsWith("--")) {
      throw errorWithCode(
        "argument_value_missing",
        `Missing value for ${name}.`,
      );
    }
    if (values.has(name)) {
      throw errorWithCode(
        "argument_duplicate",
        `Duplicate argument: ${name}.`,
      );
    }
    values.set(name, value);
  }
  const hasSimple = values.has("--simple-manifest");
  const hasStrict = values.has("--manifest");
  if (!values.has("--output") || (!hasSimple && !hasStrict)) {
    throw errorWithCode(
      "argument_required",
      "--output and exactly one of --simple-manifest or --manifest are required.",
    );
  }
  if (hasSimple && hasStrict) {
    throw errorWithCode(
      "argument_mode_conflict",
      "--simple-manifest and --manifest are mutually exclusive.",
    );
  }
  return {
    help: false,
    mode: hasSimple ? "simple" : "strict",
    input: hasSimple
      ? values.get("--simple-manifest")
      : values.get("--manifest"),
    output: values.get("--output"),
  };
}

const usageErrorCodes = new Set([
  "argument_unknown",
  "argument_value_missing",
  "argument_duplicate",
  "argument_required",
  "argument_mode_conflict",
  "manifest_path_not_absolute",
  "manifest_unreadable",
  "manifest_not_regular_file",
  "manifest_size_invalid",
  "manifest_changed_during_read",
  "manifest_json_invalid",
  "merge_manifest_schema_invalid",
  "merge_manifest_field_unknown",
  "merge_mapping_source_invalid",
  "merge_ordering_policy_invalid",
  "merge_overlap_policy_invalid",
  "merge_gap_policy_invalid",
  "merge_translate_policy_invalid",
  "merge_audio_invalid",
  "merge_audio_field_unknown",
  "merge_audio_path_invalid",
  "merge_audio_length_invalid",
  "merge_audio_sha_invalid",
  "merge_audio_duration_invalid",
  "merge_audio_duration_evidence_invalid",
  "merge_chunks_invalid",
  "merge_chunk_invalid",
  "merge_chunk_field_unknown",
  "merge_chunk_path_invalid",
  "merge_chunk_input_length_invalid",
  "merge_chunk_input_sha_invalid",
  "merge_chunk_offset_invalid",
  "merge_chunk_length_invalid",
  "merge_chunk_source_audio_length_invalid",
  "merge_chunk_source_audio_sha_invalid",
  "merge_chunk_source_audio_mismatch",
  "merge_chunk_timeline_invalid",
  "merge_chunk_path_duplicate",
  "merge_chunk_timeline_overlap",
  "simple_input_path_not_absolute",
  "simple_input_unreadable",
  "simple_input_not_regular_file",
  "simple_input_size_invalid",
  "simple_input_changed_during_read",
  "simple_input_json_invalid",
  "simple_input_schema_invalid",
  "simple_input_field_unknown",
  "simple_audio_path_invalid",
  "simple_audio_duration_invalid",
  "simple_chunks_invalid",
  "simple_chunk_invalid",
  "simple_chunk_field_unknown",
  "simple_chunk_path_invalid",
  "simple_chunk_offset_invalid",
  "simple_chunk_length_invalid",
  "simple_chunk_timeline_invalid",
  "simple_chunk_path_duplicate",
  "simple_chunk_timeline_overlap",
  "merge_limit_invalid",
  "audio_unreadable",
  "audio_not_regular_file",
  "audio_size_invalid",
  "audio_length_mismatch",
  "audio_changed_during_read",
  "audio_identity_mismatch",
  "chunk_input_unreadable",
  "chunk_input_not_regular_file",
  "chunk_input_size_invalid",
  "chunk_input_changed_during_read",
  "chunk_input_length_mismatch",
  "chunk_input_identity_mismatch",
  "chunk_json_invalid",
  "whisper_transcription_invalid",
  "whisper_translation_status_invalid",
  "whisper_translation_unsupported",
  "whisper_segment_invalid",
  "whisper_source_sha_invalid",
  "invalid_time_range",
  "segments_out_of_order",
  "chunk_segment_outside_range",
  "merged_segment_timeline_invalid",
  "merged_segment_count_exceeded",
  "transcript_schema_invalid",
  "transcript_segment_invalid",
  "merged_output_too_large",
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
    console.error(JSON.stringify({
      status: "error",
      code: error.code,
      message: error.message,
    }));
    console.error(usage());
    return 2;
  }
  if (options.help) {
    console.log(usage());
    return 0;
  }

  try {
    await requireFreshOutput(options.output);
    const merged = options.mode === "simple"
      ? await mergeWhisperSegmentTimelineFromSimpleInput(options.input)
      : await mergeWhisperSegmentTimeline(options.input);
    const outputSha256 = sha256(merged.bytes);
    await writeExclusive(options.output, merged.bytes.toString("utf8"));
    console.log(JSON.stringify({
      status: "ok",
      output: path.resolve(options.output),
      outputBytes: merged.bytes.length,
      outputSha256,
      inputKind: merged.inputKind,
      inputSha256: merged.inputSha256,
      audioSha256: merged.audioSha256,
      chunks: merged.chunkCount,
      segments: merged.document.segments.length,
    }));
    return 0;
  } catch (error) {
    console.error(JSON.stringify({
      status: "error",
      code: error.code ?? "whisper_timeline_merge_failed",
      message: error.message,
    }));
    return usageErrorCodes.has(error.code) ? 2 : 3;
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === scriptPath) {
  process.exitCode = await main(process.argv.slice(2));
}
