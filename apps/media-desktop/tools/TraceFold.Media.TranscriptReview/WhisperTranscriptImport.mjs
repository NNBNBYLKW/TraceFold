import { validateTranscriptDocument } from "../TraceFold.Media.TranscriptExport/TranscriptExport.mjs";

export const WHISPER_JSON_SOURCE_KIND = "whisper.cpp-json";
export const WHISPER_IMPORT_KIND = "whisper.cpp-json/v1";

function errorWithCode(code, message) {
  const error = new Error(message);
  error.code = code;
  return error;
}

function normalizedSha256(value) {
  if (typeof value !== "string" || !/^[a-fA-F0-9]{64}$/u.test(value)) {
    throw errorWithCode(
      "whisper_source_sha_invalid",
      "The original whisper JSON digest must be a 64-character hexadecimal value.",
    );
  }
  return value.toLowerCase();
}

export function isWhisperJsonDocument(document) {
  return document !== null
    && typeof document === "object"
    && !Array.isArray(document)
    && document.schemaVersion !== 1
    && Array.isArray(document.transcription);
}

export function normalizeWhisperTranscript(document, rawSourceSha256) {
  if (
    document === null
    || typeof document !== "object"
    || Array.isArray(document)
    || !Array.isArray(document.transcription)
  ) {
    throw errorWithCode(
      "whisper_transcription_invalid",
      "Expected a transcription array in whisper.cpp JSON.",
    );
  }
  if (
    document.params === null
    || typeof document.params !== "object"
    || Array.isArray(document.params)
    || typeof document.params.translate !== "boolean"
  ) {
    throw errorWithCode(
      "whisper_translation_status_invalid",
      "whisper.cpp params.translate must be explicitly true or false.",
    );
  }
  if (document.params.translate) {
    throw errorWithCode(
      "whisper_translation_unsupported",
      "Translated whisper.cpp output cannot be imported as source-language transcript text.",
    );
  }

  let previousStartMs = -1;
  const segments = document.transcription.map((segment, segmentIndex) => {
    if (
      segment === null
      || typeof segment !== "object"
      || Array.isArray(segment)
      || typeof segment.text !== "string"
      || segment.offsets === null
      || typeof segment.offsets !== "object"
      || Array.isArray(segment.offsets)
      || !Number.isSafeInteger(segment.offsets.from)
      || !Number.isSafeInteger(segment.offsets.to)
    ) {
      throw errorWithCode(
        "whisper_segment_invalid",
        `whisper.cpp transcription[${segmentIndex}] requires integer offsets.from/to and string text.`,
      );
    }
    const startMs = segment.offsets.from;
    const endMs = segment.offsets.to;
    if (startMs < 0 || endMs <= startMs) {
      throw errorWithCode(
        "invalid_time_range",
        `whisper.cpp transcription[${segmentIndex}] requires 0 <= offsets.from < offsets.to.`,
      );
    }
    if (startMs < previousStartMs) {
      throw errorWithCode(
        "segments_out_of_order",
        `whisper.cpp transcription[${segmentIndex}] starts before the preceding segment.`,
      );
    }
    previousStartMs = startMs;
    return {
      startMs,
      endMs,
      text: segment.text,
    };
  });

  const normalized = {
    schemaVersion: 1,
    segments,
    import: {
      kind: WHISPER_IMPORT_KIND,
      rawSourceSha256: normalizedSha256(rawSourceSha256),
      textLanguage: "source",
    },
  };
  validateTranscriptDocument(normalized);
  return normalized;
}
