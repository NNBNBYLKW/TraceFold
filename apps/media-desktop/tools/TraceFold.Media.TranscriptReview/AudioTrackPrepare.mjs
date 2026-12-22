#!/usr/bin/env node

import { createHash, randomBytes } from "node:crypto";
import { spawn } from "node:child_process";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { SIMPLE_MERGE_INPUT_KIND, MAX_MERGE_CHUNKS }
  from "./WhisperSegmentTimelineMerge.mjs";

export const AUDIO_TRACK_PREPARE_KIND =
  "tracefold.audio-track-prepare/v1";
export const NORMALIZED_SAMPLE_RATE = 16_000;
export const NORMALIZED_CHANNELS = 1;
export const NORMALIZED_BITS_PER_SAMPLE = 16;
export const DEFAULT_CHUNK_SECONDS = 30;
export const MIN_CHUNK_SECONDS = 1;
export const MAX_CHUNK_SECONDS = 3_600;
export const MAX_PROBE_OUTPUT_BYTES = 4 * 1024 * 1024;
export const MAX_PROCESS_ERROR_BYTES = 64 * 1024;
export const LOCAL_INPUT_PROTOCOL_ARGUMENTS = Object.freeze([
  "-protocol_whitelist",
  "file",
]);

const scriptPath = fileURLToPath(import.meta.url);
const BUFFER_BYTES = 1024 * 1024;
const RiffHeaderBytes = 12;
const ChunkHeaderBytes = 8;
const PcmWavHeaderBytes = 44;

export const FIXED_FFMPEG = Object.freeze({
  path: "C:\\Program Files\\ffmpeg\\bin\\ffmpeg.exe",
  lengthBytes: 153_995_264,
  sha256:
    "d5a3cdff713f3de9c3ec6cd0dd1bcd046bb0eb97712bd32d340e39d1f88def05",
});

export const FIXED_FFPROBE = Object.freeze({
  path: "C:\\Program Files\\ffmpeg\\bin\\ffprobe.exe",
  lengthBytes: 153_799_680,
  sha256:
    "e6c17a4ae25e03275adb00f664448d5d37addb88ae82372baf1dc8bbdc7c3bb2",
});

function errorWithCode(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

function ensureNotAborted(signal) {
  if (signal?.aborted) {
    throw errorWithCode(
      "audio_prepare_cancelled",
      "Audio-track preparation was cancelled.",
    );
  }
}

function absolutePath(value, code, label) {
  if (typeof value !== "string" || !path.isAbsolute(value)) {
    throw errorWithCode(code, `${label} must be an absolute path.`);
  }
  return path.resolve(value);
}

function localAudioPath(value, code, label) {
  const resolved = absolutePath(value, code, label);
  if (
    process.platform === "win32"
    && (
      resolved.startsWith("\\\\")
      || resolved.startsWith("//")
      || !/^[A-Za-z]:\\/u.test(resolved)
    )
  ) {
    throw errorWithCode(
      "audio_source_not_local",
      `${label} must be an ordinary local drive path.`,
    );
  }
  return resolved;
}

function positiveInteger(value, code, label, maximum) {
  if (
    !Number.isSafeInteger(value)
    || value <= 0
    || (maximum !== null && value > maximum)
  ) {
    throw errorWithCode(
      code,
      `${label} must be an integer from 1 to ${maximum}.`,
    );
  }
  return value;
}

function nonNegativeInteger(value, code, label, maximum) {
  if (
    !Number.isSafeInteger(value)
    || value < 0
    || (maximum !== null && value > maximum)
  ) {
    throw errorWithCode(
      code,
      `${label} must be an integer from 0 to ${maximum}.`,
    );
  }
  return value;
}

function numberOrNull(value) {
  const parsed = typeof value === "number" ? value : Number(value);
  return Number.isFinite(parsed) ? parsed : null;
}

function objectOrNull(value) {
  return value !== null
    && typeof value === "object"
    && !Array.isArray(value)
    ? value
    : null;
}

function tagValue(tags, name) {
  const source = objectOrNull(tags);
  if (source === null) return null;
  const found = Object.entries(source).find(
    ([key]) => key.toLowerCase() === name.toLowerCase(),
  );
  if (found === undefined) return null;
  const text = String(found[1]).trim();
  return text.length === 0 ? null : text;
}

function frameStartToMilliseconds(frame, sampleRate) {
  return Math.floor((frame * 1000) / sampleRate);
}

function frameDurationToMilliseconds(frameCount, sampleRate) {
  return Math.max(1, Math.ceil((frameCount * 1000) / sampleRate));
}

async function hashFile(filePath, {
  signal,
  unreadableCode = "audio_source_unreadable",
} = {}) {
  let handle;
  try {
    handle = await fs.open(filePath, "r");
  } catch (cause) {
    throw errorWithCode(
      unreadableCode,
      "The declared local file cannot be opened for reading.",
      cause,
    );
  }

  try {
    const before = await handle.stat();
    if (!before.isFile() || !Number.isSafeInteger(before.size)
        || before.size <= 0) {
      throw errorWithCode(
        "audio_source_not_regular_file",
        "The source must be a non-empty regular file.",
      );
    }
    const digest = createHash("sha256");
    const buffer = Buffer.allocUnsafe(BUFFER_BYTES);
    let position = 0;
    while (position < before.size) {
      ensureNotAborted(signal);
      const { bytesRead } = await handle.read(
        buffer,
        0,
        Math.min(buffer.length, before.size - position),
        position,
      );
      if (bytesRead === 0) {
        throw errorWithCode(
          "audio_source_changed_during_read",
          "The source changed while its identity was being checked.",
        );
      }
      digest.update(buffer.subarray(0, bytesRead));
      position += bytesRead;
    }
    const after = await handle.stat();
    if (
      after.size !== before.size
      || after.mtimeMs !== before.mtimeMs
    ) {
      throw errorWithCode(
        "audio_source_changed_during_read",
        "The source changed while its identity was being checked.",
      );
    }
    return {
      lengthBytes: before.size,
      mtimeMs: before.mtimeMs,
      sha256: digest.digest("hex"),
    };
  } finally {
    await handle.close().catch(() => {});
  }
}

async function runProcess(executable, args, {
  signal,
  stdoutLimit = MAX_PROBE_OUTPUT_BYTES,
  stderrLimit = MAX_PROCESS_ERROR_BYTES,
  failureCode = "audio_tool_failed",
  failureMessage = "The audio tool failed.",
} = {}) {
  ensureNotAborted(signal);
  return await new Promise((resolve, reject) => {
    const stdoutChunks = [];
    const stderrChunks = [];
    let stdoutBytes = 0;
    let stderrBytes = 0;
    let settled = false;
    let aborted = false;
    const child = spawn(executable, args, {
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
    });
    let pendingFailure = null;

    const finish = (error, result = null) => {
      if (settled) return;
      settled = true;
      if (signal) signal.removeEventListener("abort", onAbort);
      if (error) reject(error);
      else resolve(result);
    };
    const onAbort = () => {
      aborted = true;
      child.kill();
    };
    signal?.addEventListener("abort", onAbort, { once: true });

    child.stdout.on("data", (chunk) => {
      stdoutBytes += chunk.length;
      if (stdoutBytes > stdoutLimit) {
        if (pendingFailure === null) {
          pendingFailure = errorWithCode(
            "audio_tool_output_exceeded",
            "The audio tool produced more output than permitted.",
          );
        }
        child.kill();
        return;
      }
      if (pendingFailure === null) stdoutChunks.push(chunk);
    });
    child.stderr.on("data", (chunk) => {
      stderrBytes += chunk.length;
      if (stderrBytes <= stderrLimit) stderrChunks.push(chunk);
    });
    child.on("error", (cause) => {
      finish(errorWithCode(
        failureCode,
        failureMessage,
        cause,
      ));
    });
    child.on("close", (code) => {
      if (pendingFailure !== null) {
        finish(pendingFailure);
        return;
      }
      if (aborted || signal?.aborted) {
        finish(errorWithCode(
          "audio_prepare_cancelled",
          "Audio-track preparation was cancelled.",
        ));
        return;
      }
      const stdout = Buffer.concat(stdoutChunks);
      const stderr = Buffer.concat(stderrChunks).toString("utf8").trim();
      if (code !== 0) {
        const detail = stderr.length > 0 ? ` ${stderr.slice(0, 1000)}` : "";
        finish(errorWithCode(
          failureCode,
          `${failureMessage}${detail}`,
        ));
        return;
      }
      finish(null, { stdout, stderr });
    });
  });
}

async function runFfmpegToExclusiveFile(outputHandle, args, signal) {
  ensureNotAborted(signal);
  return await new Promise((resolve, reject) => {
    const stderrChunks = [];
    let stderrBytes = 0;
    let settled = false;
    let aborted = false;
    const child = spawn(FIXED_FFMPEG.path, args, {
      shell: false,
      windowsHide: true,
      stdio: ["ignore", outputHandle.fd, "pipe"],
    });

    const finish = (error, result = null) => {
      if (settled) return;
      settled = true;
      if (signal) signal.removeEventListener("abort", onAbort);
      if (error) reject(error);
      else resolve(result);
    };
    const onAbort = () => {
      aborted = true;
      child.kill();
    };
    signal?.addEventListener("abort", onAbort, { once: true });

    child.stderr.on("data", (chunk) => {
      stderrBytes += chunk.length;
      if (stderrBytes <= MAX_PROCESS_ERROR_BYTES) stderrChunks.push(chunk);
    });
    child.on("error", (cause) => {
      finish(errorWithCode(
        "audio_track_export_failed",
        "FFmpeg could not export the selected audio track.",
        cause,
      ));
    });
    child.on("close", (code) => {
      if (aborted || signal?.aborted) {
        finish(errorWithCode(
          "audio_prepare_cancelled",
          "Audio-track preparation was cancelled.",
        ));
        return;
      }
      const stderr = Buffer.concat(stderrChunks).toString("utf8").trim();
      if (code !== 0) {
        const detail = stderr.length > 0 ? ` ${stderr.slice(0, 1000)}` : "";
        finish(errorWithCode(
          "audio_track_export_failed",
          `FFmpeg could not export the selected audio track.${detail}`,
        ));
        return;
      }
      finish(null, { stderr });
    });
  });
}

async function fixedToolIdentity(tool, label, signal) {
  ensureNotAborted(signal);
  let handle;
  try {
    handle = await fs.open(tool.path, "r");
  } catch (cause) {
    throw errorWithCode(
      "audio_tool_missing",
      `${label} is unavailable at the pinned path.`,
      cause,
    );
  }
  try {
    const stat = await handle.stat();
    if (!stat.isFile() || stat.size !== tool.lengthBytes) {
      throw errorWithCode(
        "audio_tool_identity_mismatch",
        `${label} size differs from the pinned identity.`,
      );
    }
  } finally {
    await handle.close().catch(() => {});
  }
  const identity = await hashFile(tool.path, {
    signal,
    unreadableCode: "audio_tool_missing",
  });
  if (identity.sha256 !== tool.sha256) {
    throw errorWithCode(
      "audio_tool_identity_mismatch",
      `${label} SHA-256 differs from the pinned identity.`,
    );
  }
  return {
    path: tool.path,
    lengthBytes: tool.lengthBytes,
    sha256: tool.sha256,
  };
}

export async function verifyFixedAudioTools(signal = undefined) {
  return {
    ffmpeg: await fixedToolIdentity(FIXED_FFMPEG, "FFmpeg", signal),
    ffprobe: await fixedToolIdentity(FIXED_FFPROBE, "FFprobe", signal),
  };
}

async function probeMedia(sourcePath, signal) {
  const result = await runProcess(
    FIXED_FFPROBE.path,
    [
      "-v", "error",
      "-show_entries",
      "format=format_name,duration,start_time:"
        + "stream=index,codec_type,codec_name,sample_rate,channels,"
        + "start_time,duration:stream_tags=language,title,handler_name",
      "-of", "json",
      ...LOCAL_INPUT_PROTOCOL_ARGUMENTS,
      sourcePath,
    ],
    { signal },
  );
  let document;
  try {
    document = JSON.parse(
      new TextDecoder("utf-8", { fatal: true }).decode(result.stdout),
    );
  } catch (cause) {
    throw errorWithCode(
      "audio_probe_json_invalid",
      "FFprobe did not return valid UTF-8 JSON.",
      cause,
    );
  }
  if (!Array.isArray(document.streams)) {
    throw errorWithCode(
      "audio_probe_shape_invalid",
      "FFprobe output has no streams array.",
    );
  }
  return {
    format: objectOrNull(document.format) ?? {},
    streams: document.streams,
  };
}

function describeAudioTracks(probe) {
  const audioStreams = probe.streams.filter(
    (stream) => stream.codec_type === "audio",
  );
  return audioStreams.map((stream, index) => {
    const tags = objectOrNull(stream.tags) ?? {};
    const language = tagValue(tags, "language");
    const title = tagValue(tags, "title");
    const handlerName = tagValue(tags, "handler_name");
    return {
      audioTrackOrdinal: index + 1,
      streamIndex: stream.index,
      codecName: stream.codec_name ?? null,
      sampleRate: numberOrNull(stream.sample_rate),
      channels: numberOrNull(stream.channels),
      startTimeSeconds: numberOrNull(stream.start_time),
      durationSeconds: numberOrNull(stream.duration),
      language,
      title,
      handlerName,
      displayName: title ?? handlerName,
      languageState: language === null ? "missing" : "provided",
      displayNameState:
        title === null && handlerName === null ? "missing" : "provided",
    };
  });
}

export async function listAudioTracks(sourcePath, {
  signal = undefined,
} = {}) {
  const source = localAudioPath(
    sourcePath,
    "audio_source_path_invalid",
    "Source",
  );
  await verifyFixedAudioTools(signal);
  const probe = await probeMedia(source, signal);
  const tracks = describeAudioTracks(probe);
  if (tracks.length === 0) {
    throw errorWithCode(
      "audio_tracks_missing",
      "The source contains no audio streams.",
    );
  }
  return {
    schemaVersion: 1,
    status: "ok",
    source: {
      path: source,
      formatName: probe.format.format_name ?? null,
      containerStartTimeSeconds:
        numberOrNull(probe.format.start_time),
      containerDurationSeconds:
        numberOrNull(probe.format.duration),
      hasVideo: probe.streams.some(
        (stream) => stream.codec_type === "video",
      ),
    },
    audioTrackCount: tracks.length,
    audioTracks: tracks,
  };
}

async function readExactly(handle, length, position) {
  const buffer = Buffer.alloc(length);
  let total = 0;
  while (total < length) {
    const { bytesRead } = await handle.read(
      buffer,
      total,
      length - total,
      position + total,
    );
    if (bytesRead === 0) {
      throw errorWithCode(
        "audio_wav_truncated",
        "The normalized WAV is truncated.",
      );
    }
    total += bytesRead;
  }
  return buffer;
}

export async function readPcmWavLayout(filePath, {
  signal = undefined,
} = {}) {
  let handle;
  try {
    handle = await fs.open(filePath, "r");
  } catch (cause) {
    throw errorWithCode(
      "audio_wav_unreadable",
      "The normalized WAV cannot be opened.",
      cause,
    );
  }
  try {
    const stat = await handle.stat();
    if (!stat.isFile() || stat.size < RiffHeaderBytes) {
      throw errorWithCode(
        "audio_wav_invalid",
        "The normalized WAV is not a regular RIFF file.",
      );
    }
    const header = await readExactly(handle, RiffHeaderBytes, 0);
    if (header.toString("ascii", 0, 4) === "RF64") {
      throw errorWithCode(
        "audio_wav_rf64_unsupported",
        "RF64 WAV output is outside this first preparation slice.",
      );
    }
    if (
      header.toString("ascii", 0, 4) !== "RIFF"
      || header.toString("ascii", 8, 12) !== "WAVE"
    ) {
      throw errorWithCode(
        "audio_wav_invalid",
        "The normalized WAV has an invalid RIFF/WAVE header.",
      );
    }

    let position = RiffHeaderBytes;
    let format = null;
    let data = null;
    while (position + ChunkHeaderBytes <= stat.size) {
      ensureNotAborted(signal);
      const chunkHeader = await readExactly(
        handle,
        ChunkHeaderBytes,
        position,
      );
      const id = chunkHeader.toString("ascii", 0, 4);
      const size = chunkHeader.readUInt32LE(4);
      const contentOffset = position + ChunkHeaderBytes;
      if (contentOffset + size > stat.size) {
        throw errorWithCode(
          "audio_wav_invalid",
          "The normalized WAV contains a truncated chunk.",
        );
      }
      if (id === "fmt ") {
        if (format !== null || size < 16) {
          throw errorWithCode(
            "audio_wav_invalid",
            "The normalized WAV has an invalid fmt chunk.",
          );
        }
        const fmtBytes = await readExactly(handle, Math.min(size, 40), contentOffset);
        format = {
          audioFormat: fmtBytes.readUInt16LE(0),
          channels: fmtBytes.readUInt16LE(2),
          sampleRate: fmtBytes.readUInt32LE(4),
          byteRate: fmtBytes.readUInt32LE(8),
          blockAlign: fmtBytes.readUInt16LE(12),
          bitsPerSample: fmtBytes.readUInt16LE(14),
        };
      } else if (id === "data") {
        if (data !== null) {
          throw errorWithCode(
            "audio_wav_invalid",
            "The normalized WAV has multiple data chunks.",
          );
        }
        data = { offset: contentOffset, bytes: size };
      }
      position = contentOffset + size + (size % 2);
    }

    if (format === null || data === null) {
      throw errorWithCode(
        "audio_wav_invalid",
        "The normalized WAV lacks fmt or data.",
      );
    }
    if (
      format.audioFormat !== 1
      || format.channels !== NORMALIZED_CHANNELS
      || format.sampleRate !== NORMALIZED_SAMPLE_RATE
      || format.bitsPerSample !== NORMALIZED_BITS_PER_SAMPLE
      || format.blockAlign !== 2
      || format.byteRate !== NORMALIZED_SAMPLE_RATE * 2
    ) {
      throw errorWithCode(
        "audio_wav_format_unexpected",
        "The normalized WAV is not 16 kHz mono signed 16-bit PCM.",
      );
    }
    if (data.bytes === 0 || data.bytes % format.blockAlign !== 0) {
      throw errorWithCode(
        "audio_wav_invalid",
        "The normalized WAV has an invalid PCM data length.",
      );
    }
    return {
      lengthBytes: stat.size,
      sampleRate: format.sampleRate,
      channels: format.channels,
      bitsPerSample: format.bitsPerSample,
      blockAlign: format.blockAlign,
      dataOffset: data.offset,
      dataBytes: data.bytes,
      frameCount: data.bytes / format.blockAlign,
    };
  } finally {
    await handle.close().catch(() => {});
  }
}

async function finalizePipedPcmWav(handle, signal) {
  const stat = await handle.stat();
  if (!stat.isFile() || stat.size < RiffHeaderBytes) {
    throw errorWithCode(
      "audio_wav_invalid",
      "The piped WAV output is not a non-empty RIFF file.",
    );
  }
  const header = await readExactly(handle, RiffHeaderBytes, 0);
  if (
    header.toString("ascii", 0, 4) !== "RIFF"
    || header.toString("ascii", 8, 12) !== "WAVE"
  ) {
    throw errorWithCode(
      "audio_wav_invalid",
      "The piped WAV output has an invalid RIFF/WAVE header.",
    );
  }

  const declaredRiffSize = header.readUInt32LE(4);
  let position = RiffHeaderBytes;
  let format = null;
  let data = null;
  while (position + ChunkHeaderBytes <= stat.size) {
    ensureNotAborted(signal);
    const chunkHeader = await readExactly(
      handle,
      ChunkHeaderBytes,
      position,
    );
    const id = chunkHeader.toString("ascii", 0, 4);
    const declaredSize = chunkHeader.readUInt32LE(4);
    const contentOffset = position + ChunkHeaderBytes;
    if (declaredSize === 0xffff_ffff) {
      if (id !== "data" || data !== null) {
        throw errorWithCode(
          "audio_wav_invalid",
          "Only the final data chunk may use streaming length placeholders.",
        );
      }
      data = {
        headerOffset: position,
        offset: contentOffset,
        bytes: stat.size - contentOffset,
        streamingSize: true,
      };
      break;
    }
    if (contentOffset + declaredSize > stat.size) {
      throw errorWithCode(
        "audio_wav_invalid",
        "The piped WAV output contains a truncated chunk.",
      );
    }
    if (id === "fmt ") {
      if (format !== null || declaredSize < 16) {
        throw errorWithCode(
          "audio_wav_invalid",
          "The piped WAV output has an invalid fmt chunk.",
        );
      }
      const fmtBytes = await readExactly(
        handle,
        Math.min(declaredSize, 40),
        contentOffset,
      );
      format = {
        audioFormat: fmtBytes.readUInt16LE(0),
        channels: fmtBytes.readUInt16LE(2),
        sampleRate: fmtBytes.readUInt32LE(4),
        blockAlign: fmtBytes.readUInt16LE(12),
        bitsPerSample: fmtBytes.readUInt16LE(14),
      };
    } else if (id === "data") {
      if (data !== null) {
        throw errorWithCode(
          "audio_wav_invalid",
          "The piped WAV output has multiple data chunks.",
        );
      }
      data = {
        headerOffset: position,
        offset: contentOffset,
        bytes: declaredSize,
        streamingSize: false,
      };
    }
    position = contentOffset + declaredSize + (declaredSize % 2);
  }

  if (format === null || data === null) {
    throw errorWithCode(
      "audio_wav_invalid",
      "The piped WAV output lacks fmt or data.",
    );
  }
  if (
    format.audioFormat !== 1
    || format.channels !== NORMALIZED_CHANNELS
    || format.sampleRate !== NORMALIZED_SAMPLE_RATE
    || format.bitsPerSample !== NORMALIZED_BITS_PER_SAMPLE
    || format.blockAlign !== 2
  ) {
    throw errorWithCode(
      "audio_wav_format_unexpected",
      "The piped WAV output is not 16 kHz mono signed 16-bit PCM.",
    );
  }
  if (
    !Number.isSafeInteger(data.bytes)
    || data.bytes <= 0
    || data.bytes % format.blockAlign !== 0
  ) {
    throw errorWithCode(
      "audio_wav_invalid",
      "The piped WAV output has an invalid PCM data length.",
    );
  }
  if (data.streamingSize && data.offset + data.bytes !== stat.size) {
    throw errorWithCode(
      "audio_wav_invalid",
      "The streaming WAV data is not the final file payload.",
    );
  }
  if (
    stat.size - 8 > 0xffff_ffff
    || data.bytes > 0xffff_ffff
  ) {
    throw errorWithCode(
      "audio_wav_too_large",
      "The normalized WAV exceeds RIFF length limits.",
    );
  }

  const sizeBytes = Buffer.alloc(4);
  if (declaredRiffSize === 0xffff_ffff) {
    sizeBytes.writeUInt32LE(stat.size - 8, 0);
    await writeAll(handle, sizeBytes, 4);
  } else if (declaredRiffSize !== stat.size - 8) {
    throw errorWithCode(
      "audio_wav_invalid",
      "The piped WAV RIFF size differs from the actual file length.",
    );
  }
  if (data.streamingSize) {
    sizeBytes.writeUInt32LE(data.bytes, 0);
    await writeAll(handle, sizeBytes, data.headerOffset + 4);
  }
  await handle.sync();
}

function pcmWavHeader(dataBytes, layout) {
  if (!Number.isSafeInteger(dataBytes) || dataBytes <= 0) {
    throw errorWithCode(
      "audio_chunk_invalid",
      "A PCM WAV chunk must contain at least one data byte.",
    );
  }
  if (dataBytes > 0xffff_ffff - 36) {
    throw errorWithCode(
      "audio_chunk_too_large",
      "A PCM WAV chunk exceeds the RIFF size limit.",
    );
  }
  const header = Buffer.alloc(PcmWavHeaderBytes);
  header.write("RIFF", 0, "ascii");
  header.writeUInt32LE(dataBytes + 36, 4);
  header.write("WAVE", 8, "ascii");
  header.write("fmt ", 12, "ascii");
  header.writeUInt32LE(16, 16);
  header.writeUInt16LE(1, 20);
  header.writeUInt16LE(layout.channels, 22);
  header.writeUInt32LE(layout.sampleRate, 24);
  header.writeUInt32LE(layout.sampleRate * layout.blockAlign, 28);
  header.writeUInt16LE(layout.blockAlign, 32);
  header.writeUInt16LE(layout.bitsPerSample, 34);
  header.write("data", 36, "ascii");
  header.writeUInt32LE(dataBytes, 40);
  return header;
}

async function writeAll(handle, buffer, position) {
  let written = 0;
  while (written < buffer.length) {
    const result = await handle.write(
      buffer,
      written,
      buffer.length - written,
      position + written,
    );
    if (result.bytesWritten <= 0) {
      throw errorWithCode(
        "audio_chunk_write_failed",
        "A PCM WAV chunk could not be written.",
      );
    }
    written += result.bytesWritten;
  }
}

export async function openExclusiveOwnedFile(
  filePath,
  onCreated = undefined,
) {
  const handle = await fs.open(filePath, "wx+");
  try {
    onCreated?.();
    return handle;
  } catch (error) {
    await handle.close().catch(() => {});
    await fs.unlink(filePath).catch(() => {});
    throw error;
  }
}

export async function writeChunk(
  sourceHandle,
  sourceOffset,
  chunkPath,
  frameCount,
  layout,
  signal,
  onCreated = undefined,
  { skipIfAllZero = false } = {},
) {
  const dataBytes = frameCount * layout.blockAlign;
  const header = pcmWavHeader(dataBytes, layout);
  const digest = createHash("sha256");
  digest.update(header);
  let destination;
  let hasNonZeroSamples = false;
  try {
    destination = await openExclusiveOwnedFile(chunkPath, onCreated);
    await writeAll(destination, header, 0);
    const buffer = Buffer.allocUnsafe(BUFFER_BYTES);
    let copied = 0;
    while (copied < dataBytes) {
      ensureNotAborted(signal);
      const toRead = Math.min(buffer.length, dataBytes - copied);
      const { bytesRead } = await sourceHandle.read(
        buffer,
        0,
        toRead,
        sourceOffset + copied,
      );
      if (bytesRead !== toRead) {
        throw errorWithCode(
          "audio_wav_truncated",
          "The normalized WAV changed while chunks were being written.",
        );
      }
      const data = buffer.subarray(0, bytesRead);
      await writeAll(destination, data, PcmWavHeaderBytes + copied);
      digest.update(data);
      if (skipIfAllZero && !hasNonZeroSamples) {
        for (let byteIndex = 0; byteIndex < data.length; byteIndex += 1) {
          if (data[byteIndex] !== 0) {
            hasNonZeroSamples = true;
            break;
          }
        }
      }
      copied += bytesRead;
    }
    await destination.sync();
    const identity = {
      lengthBytes: PcmWavHeaderBytes + dataBytes,
      sha256: digest.digest("hex"),
    };
    if (!skipIfAllZero) {
      return identity;
    }
    return {
      ...identity,
      hasNonZeroSamples,
      skipped: !hasNonZeroSamples,
    };
  } finally {
    await destination?.close().catch(() => {});
  }
}

export async function writeJsonExclusive(
  filePath,
  value,
  onCreated = undefined,
) {
  const text = `${JSON.stringify(value, null, 2)}\n`;
  let handle;
  try {
    handle = await openExclusiveOwnedFile(filePath, onCreated);
    await handle.writeFile(text, { encoding: "utf8" });
    await handle.sync();
  } finally {
    await handle?.close().catch(() => {});
  }
}

function normalizedOwnedRelativePath(root, candidate) {
  const relative = path.relative(
    path.resolve(root),
    path.resolve(candidate),
  );
  if (
    relative.length === 0
    || relative === ".."
    || relative.startsWith(`..${path.sep}`)
    || path.isAbsolute(relative)
  ) {
    return null;
  }
  return relative.split(path.sep).join("/");
}

async function listRelativeDirectoryEntries(
  root,
  directory,
  fileSystem,
) {
  const entries = await fileSystem.readdir(directory, {
    withFileTypes: true,
  });
  return entries
    .map((entry) => normalizedOwnedRelativePath(
      root,
      path.join(directory, entry.name),
    ))
    .filter((entry) => entry !== null)
    .sort();
}

export async function cleanupOwnedStaging({
  stagingDirectory,
  ownedFiles = [],
  ownedDirectories = [],
  fileSystem = fs,
}) {
  const root = path.resolve(stagingDirectory);
  const removedFiles = [];
  const removedDirectories = [];
  const preservedPaths = new Set();
  const failures = [];

  for (const filePath of ownedFiles) {
    const relative = normalizedOwnedRelativePath(root, filePath);
    if (relative === null) {
      failures.push({
        path: null,
        code: "cleanup_path_outside_owned_root",
      });
      continue;
    }
    try {
      await fileSystem.unlink(filePath);
      removedFiles.push(relative);
    } catch (error) {
      if (error?.code === "ENOENT") continue;
      preservedPaths.add(relative);
      failures.push({
        path: relative,
        code: error?.code ?? "cleanup_file_failed",
      });
    }
  }

  const orderedDirectories = [...ownedDirectories].sort(
    (left, right) => right.length - left.length,
  );
  for (const directoryPath of orderedDirectories) {
    const relative = normalizedOwnedRelativePath(root, directoryPath);
    if (relative === null) {
      failures.push({
        path: null,
        code: "cleanup_path_outside_owned_root",
      });
      continue;
    }
    try {
      await fileSystem.rmdir(directoryPath);
      removedDirectories.push(relative);
    } catch (error) {
      if (error?.code === "ENOENT") continue;
      if (error?.code === "ENOTEMPTY" || error?.code === "EEXIST") {
        preservedPaths.add(relative);
        try {
          for (const child of await listRelativeDirectoryEntries(
            root,
            directoryPath,
            fileSystem,
          )) {
            preservedPaths.add(child);
          }
        } catch (readError) {
          failures.push({
            path: relative,
            code: readError?.code ?? "cleanup_directory_read_failed",
          });
        }
        continue;
      }
      preservedPaths.add(relative);
      failures.push({
        path: relative,
        code: error?.code ?? "cleanup_directory_failed",
      });
    }
  }

  try {
    await fileSystem.rmdir(root);
    removedDirectories.push("");
  } catch (error) {
    if (error?.code !== "ENOENT") {
      if (error?.code === "ENOTEMPTY" || error?.code === "EEXIST") {
        preservedPaths.add("");
        try {
          for (const child of await listRelativeDirectoryEntries(
            root,
            root,
            fileSystem,
          )) {
            preservedPaths.add(child);
          }
        } catch (readError) {
          failures.push({
            path: "",
            code: readError?.code ?? "cleanup_directory_read_failed",
          });
        }
      } else {
        preservedPaths.add("");
        failures.push({
          path: "",
          code: error?.code ?? "cleanup_directory_failed",
        });
      }
    }
  }

  return {
    complete: failures.length === 0 && preservedPaths.size === 0,
    removedFiles: removedFiles.sort(),
    removedDirectories: removedDirectories.sort(),
    preservedPaths: [...preservedPaths].sort(),
    failures,
  };
}

export async function prepareAudioTrack({
  sourcePath,
  streamIndex,
  outputDirectory,
  chunkSeconds = DEFAULT_CHUNK_SECONDS,
  skipDigitalSilence = false,
  signal = undefined,
}) {
  ensureNotAborted(signal);
  const source = localAudioPath(
    sourcePath,
    "audio_source_path_invalid",
    "Source",
  );
  const output = absolutePath(
    outputDirectory,
    "audio_output_path_invalid",
    "Output directory",
  );
  const selectedStreamIndex = nonNegativeInteger(
    streamIndex,
    "audio_stream_index_invalid",
    "stream index",
    Number.MAX_SAFE_INTEGER,
  );
  const chunkLengthSeconds = positiveInteger(
    chunkSeconds,
    "audio_chunk_seconds_invalid",
    "chunk seconds",
    MAX_CHUNK_SECONDS,
  );
  if (typeof skipDigitalSilence !== "boolean") {
    throw errorWithCode(
      "audio_skip_digital_silence_invalid",
      "skipDigitalSilence must be a boolean.",
    );
  }
  if (chunkLengthSeconds < MIN_CHUNK_SECONDS) {
    throw errorWithCode(
      "audio_chunk_seconds_invalid",
      `chunk seconds must be at least ${MIN_CHUNK_SECONDS}.`,
    );
  }
  const parentDirectory = path.dirname(output);
  const parentStat = await fs.stat(parentDirectory).catch((cause) => {
    throw errorWithCode(
      "audio_output_parent_missing",
      "The output parent directory is unavailable.",
      cause,
    );
  });
  if (!parentStat.isDirectory()) {
    throw errorWithCode(
      "audio_output_parent_not_directory",
      "The output parent must be a directory.",
    );
  }
  await fs.lstat(output).then(
    () => {
      throw errorWithCode(
        "audio_output_exists",
        "The output directory already exists.",
      );
    },
    (error) => {
      if (error?.code !== "ENOENT") throw error;
    },
  );

  const toolsBefore = await verifyFixedAudioTools(signal);
  const sourceIdentityBefore = await hashFile(source, { signal });
  const probe = await probeMedia(source, signal);
  const tracks = describeAudioTracks(probe);
  const selected = tracks.find(
    (track) => track.streamIndex === selectedStreamIndex,
  );
  if (selected === undefined) {
    throw errorWithCode(
      "audio_stream_not_found",
      "The selected stream index is not an audio stream in this source.",
    );
  }

  const stagingName =
    `.${path.basename(output)}.partial-${randomBytes(8).toString("hex")}`;
  const stagingDirectory = path.join(parentDirectory, stagingName);
  const ownedFiles = new Set();
  const ownedDirectories = new Set();
  let stagingCreated = false;
  try {
    await fs.mkdir(stagingDirectory, { mode: 0o700 });
    stagingCreated = true;
    const chunksDirectory = path.join(stagingDirectory, "chunks");
    const whisperDirectory = path.join(stagingDirectory, "whisper");
    await fs.mkdir(chunksDirectory);
    ownedDirectories.add(chunksDirectory);
    await fs.mkdir(whisperDirectory);
    ownedDirectories.add(whisperDirectory);
    const normalizedPath = path.join(
      stagingDirectory,
      "selected-track.wav",
    );
    const publishedNormalizedPath = path.join(
      output,
      "selected-track.wav",
    );
    const publishedWhisperDirectory = path.join(output, "whisper");

    const exportHandle = await openExclusiveOwnedFile(
      normalizedPath,
      () => ownedFiles.add(normalizedPath),
    );
    try {
      await runFfmpegToExclusiveFile(
        exportHandle,
        [
          "-nostdin",
          "-hide_banner",
          "-v", "error",
          ...LOCAL_INPUT_PROTOCOL_ARGUMENTS,
          "-i", source,
          "-map", `0:${selectedStreamIndex}`,
          "-map_metadata", "-1",
          "-map_chapters", "-1",
          "-vn",
          "-sn",
          "-dn",
          "-af", "aresample=16000,asetpts=N/SR/TB",
          "-ac", String(NORMALIZED_CHANNELS),
          "-ar", String(NORMALIZED_SAMPLE_RATE),
          "-c:a", "pcm_s16le",
          "-protocol_whitelist", "pipe",
          "-f", "wav",
          "pipe:1",
        ],
        signal,
      );
      await finalizePipedPcmWav(exportHandle, signal);
    } finally {
      await exportHandle.close().catch(() => {});
    }

    const layout = await readPcmWavLayout(normalizedPath, { signal });
    const chunkFrames =
      chunkLengthSeconds * NORMALIZED_SAMPLE_RATE;
    const chunkCount = Math.ceil(layout.frameCount / chunkFrames);
    if (chunkCount > MAX_MERGE_CHUNKS) {
      throw errorWithCode(
        "audio_chunk_count_exceeded",
        `Preparation would produce more than ${MAX_MERGE_CHUNKS} chunks.`,
      );
    }

    const normalizedIdentity = await hashFile(normalizedPath, {
      signal,
      unreadableCode: "audio_normalized_unreadable",
    });
    const audioDurationMs = frameDurationToMilliseconds(
      layout.frameCount,
      layout.sampleRate,
    );
    const chunks = [];
    let normalizedHandle;
    try {
      normalizedHandle = await fs.open(normalizedPath, "r");
      for (let index = 0; index < chunkCount; index += 1) {
        ensureNotAborted(signal);
        const startFrame = index * chunkFrames;
        const frameCount = Math.min(
          chunkFrames,
          layout.frameCount - startFrame,
        );
        const baseName = `chunk-${String(index).padStart(5, "0")}`;
        const fileName = `${baseName}.wav`;
        const whisperFileName = `${baseName}.json`;
        const dataBytes = frameCount * layout.blockAlign;
        const chunkPath = path.join(chunksDirectory, fileName);
        const publishedChunkPath = path.join(output, "chunks", fileName);
        const identity = await writeChunk(
          normalizedHandle,
          layout.dataOffset + startFrame * layout.blockAlign,
          chunkPath,
          frameCount,
          layout,
          signal,
          () => ownedFiles.add(chunkPath),
          { skipIfAllZero: skipDigitalSilence },
        );
        const startMs = frameStartToMilliseconds(
          startFrame,
          layout.sampleRate,
        );
        const chunk = {
          index,
          fileName,
          startFrame,
          frameCount,
          dataBytes,
          startMs,
          lengthMs: frameDurationToMilliseconds(
            frameCount,
            layout.sampleRate,
          ),
        };
        if (skipDigitalSilence) {
          chunk.sourcePcmRange = {
            startFrame,
            endFrameExclusive: startFrame + frameCount,
            frameCount,
            dataBytes,
          };
          chunk.reconstructedWav = {
            lengthBytes: identity.lengthBytes,
            sha256: identity.sha256,
            persisted: false,
          };
          chunk.diskChunk = {
            path: publishedChunkPath,
            lengthBytes: identity.lengthBytes,
            sha256: identity.sha256,
            persisted: true,
          };
          chunk.hasNonZeroSamples = identity.hasNonZeroSamples;
          chunk.includedInMergeInput = !identity.skipped;
          chunk.skipReason = identity.skipped
            ? "digital-silence-all-pcm16-samples-zero"
            : null;
          chunk.whisperInput = identity.skipped
            ? null
            : path.join(
              publishedWhisperDirectory,
              whisperFileName,
            );
        } else {
          chunk.lengthBytes = identity.lengthBytes;
          chunk.sha256 = identity.sha256;
          chunk.whisperInput = path.join(
            publishedWhisperDirectory,
            whisperFileName,
          );
        }
        chunks.push(chunk);
      }
    } finally {
      await normalizedHandle?.close().catch(() => {});
    }

    const transcribableChunks = skipDigitalSilence
      ? chunks.filter((chunk) => chunk.includedInMergeInput)
      : chunks;
    const hasMergeInput = !skipDigitalSilence
      || transcribableChunks.length > 0;
    const mergeInput = hasMergeInput
      ? {
        schemaVersion: 1,
        kind: SIMPLE_MERGE_INPUT_KIND,
        audioPath: publishedNormalizedPath,
        audioDurationMs,
        chunks: transcribableChunks.map((chunk) => ({
          path: chunk.whisperInput,
          offsetMs: chunk.startMs,
          lengthMs: chunk.lengthMs,
        })),
      }
      : null;
    const stagedMergeInputPath = path.join(
      stagingDirectory,
      "merge-input.json",
    );
    const publishedMergeInputPath = path.join(
      output,
      "merge-input.json",
    );
    if (mergeInput !== null) {
      await writeJsonExclusive(
        stagedMergeInputPath,
        mergeInput,
        () => ownedFiles.add(stagedMergeInputPath),
      );
    } else {
      await fs.rmdir(whisperDirectory);
      ownedDirectories.delete(whisperDirectory);
    }

    const sourceIdentityAfter = await hashFile(source, { signal });
    if (
      sourceIdentityAfter.lengthBytes !== sourceIdentityBefore.lengthBytes
      || sourceIdentityAfter.sha256 !== sourceIdentityBefore.sha256
      || sourceIdentityAfter.mtimeMs !== sourceIdentityBefore.mtimeMs
    ) {
      throw errorWithCode(
        "audio_source_changed",
        "The source changed during track preparation.",
      );
    }
    const toolsAfter = await verifyFixedAudioTools(signal);
    if (
      toolsAfter.ffmpeg.sha256 !== toolsBefore.ffmpeg.sha256
      || toolsAfter.ffprobe.sha256 !== toolsBefore.ffprobe.sha256
    ) {
      throw errorWithCode(
        "audio_tool_changed",
        "A pinned audio tool changed during preparation.",
      );
    }

    const preparedPath = path.join(
      stagingDirectory,
      "PREPARED.json",
    );
    await writeJsonExclusive(preparedPath, {
      schemaVersion: 1,
      kind: AUDIO_TRACK_PREPARE_KIND,
      source: {
        path: source,
        lengthBytes: sourceIdentityBefore.lengthBytes,
        sha256: sourceIdentityBefore.sha256,
        formatName: probe.format.format_name ?? null,
        containerStartTimeSeconds:
          numberOrNull(probe.format.start_time),
        containerDurationSeconds:
          numberOrNull(probe.format.duration),
        hasVideo: probe.streams.some(
          (stream) => stream.codec_type === "video",
        ),
        audioTrackCount: tracks.length,
      },
      selection: selected,
      inputProtocolPolicy: {
        allowedProtocols: ["file"],
        ffprobeArguments:
          [...LOCAL_INPUT_PROTOCOL_ARGUMENTS, "<source>"],
        ffmpegInputArguments:
          [...LOCAL_INPUT_PROTOCOL_ARGUMENTS, "-i", "<source>"],
        ffmpegOutputArguments: [
          "-protocol_whitelist",
          "pipe",
          "-f",
          "wav",
          "pipe:1",
        ],
        normalizedOutputOwnership:
          "exclusive-create-before-ffmpeg-pipe",
      },
      timeline: {
        normalization: "decoded-sample-zero-origin",
        selectedAudioStartTimeSeconds:
          selected.startTimeSeconds,
        containerStartTimeSeconds:
          numberOrNull(probe.format.start_time),
        videoPtsPreserved: false,
        sourceLeadingAudioGapPreserved: false,
        note:
          "Transcript times bind to the normalized selected-track WAV; "
          + "container/video PTS is not used as the review clock.",
      },
      millisecondMapping: {
        chunkStart: "floor-to-ms",
        chunkDuration: "ceil-to-at-least-1-ms",
        exactBoundary: "PCM sample frames",
      },
      normalizedAudio: {
        path: publishedNormalizedPath,
        lengthBytes: normalizedIdentity.lengthBytes,
        sha256: normalizedIdentity.sha256,
        sampleRate: layout.sampleRate,
        channels: layout.channels,
        bitsPerSample: layout.bitsPerSample,
        frameCount: layout.frameCount,
        durationMs: audioDurationMs,
      },
      chunkSeconds: chunkLengthSeconds,
      chunkCount,
      ...(skipDigitalSilence ? {
        transcribableChunkCount: transcribableChunks.length,
        skippedChunkCount: chunkCount - transcribableChunks.length,
        silencePolicy: {
          enabled: true,
          criterion: "all-pcm16-samples-exactly-zero",
          scope: "whisper-task-only",
          fullSilentWavsRetained: true,
          skippedChunksExcludedFromWhisper: true,
          mergeInputContainsOnlyTranscribableChunks: true,
        },
      } : {}),
      chunks,
      mergeInputPath: hasMergeInput ? publishedMergeInputPath : null,
      whisperOutputsDirectory:
        hasMergeInput ? publishedWhisperDirectory : null,
      tools: toolsBefore,
    }, () => ownedFiles.add(preparedPath));

    try {
      await fs.rename(stagingDirectory, output);
    } catch (cause) {
      if (
        cause?.code === "EEXIST"
        || cause?.code === "ENOTEMPTY"
        || cause?.code === "EPERM"
      ) {
        throw errorWithCode(
          "audio_output_exists",
          "The output directory appeared during preparation.",
          cause,
        );
      }
      throw cause;
    }
    stagingCreated = false;
    return {
      schemaVersion: 1,
      status: hasMergeInput ? "ok" : "no-transcribable-audio",
      outputDirectory: output,
      selectedTrack: selected,
      normalizedAudio: path.join(output, "selected-track.wav"),
      mergeInput: hasMergeInput
        ? path.join(output, "merge-input.json")
        : null,
      preparedReport: path.join(output, "PREPARED.json"),
      chunksDirectory: path.join(output, "chunks"),
      whisperOutputsDirectory: hasMergeInput
        ? path.join(output, "whisper")
        : null,
      chunkCount,
      ...(skipDigitalSilence ? {
        transcribableChunkCount: transcribableChunks.length,
        skippedChunkCount: chunkCount - transcribableChunks.length,
      } : {}),
      audioDurationMs,
      tools: toolsBefore,
    };
  } catch (error) {
    if (stagingCreated) {
      let cleanup;
      try {
        cleanup = await cleanupOwnedStaging({
          stagingDirectory,
          ownedFiles: [...ownedFiles],
          ownedDirectories: [...ownedDirectories],
        });
      } catch (cleanupError) {
        cleanup = {
          complete: false,
          removedFiles: [],
          removedDirectories: [],
          preservedPaths: [""],
          failures: [{
            path: "",
            code: cleanupError?.code ?? "cleanup_failed",
          }],
        };
      }
      if (!cleanup.complete && error !== null
          && typeof error === "object") {
        error.cleanup = cleanup;
      }
    }
    throw error;
  }
}

export function parseAudioTrackPrepareArguments(argv) {
  if (argv.length === 0 || argv.includes("--help") || argv.includes("-h")) {
    return { mode: "help" };
  }
  if (argv[0] === "--list-tracks") {
    if (argv.length !== 2 || argv[1].startsWith("--")) {
      throw errorWithCode(
        "argument_invalid",
        "--list-tracks requires exactly one source path.",
      );
    }
    return { mode: "list", sourcePath: argv[1] };
  }

  const values = new Map();
  let skipDigitalSilence = false;
  for (let index = 0; index < argv.length;) {
    const name = argv[index];
    if (name === "--skip-digital-silence") {
      if (skipDigitalSilence) {
        throw errorWithCode(
          "argument_duplicate",
          "Duplicate argument: --skip-digital-silence.",
        );
      }
      skipDigitalSilence = true;
      index += 1;
      continue;
    }
    const value = argv[index + 1];
    if (!["--source", "--stream-index", "--output-dir",
          "--chunk-seconds"].includes(name)) {
      throw errorWithCode(
        "argument_unknown",
        `Unknown argument: ${name}.`,
      );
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
    index += 2;
  }
  if (
    !values.has("--source")
    || !values.has("--stream-index")
    || !values.has("--output-dir")
  ) {
    throw errorWithCode(
      "argument_required",
      "--source, --stream-index and --output-dir are required.",
    );
  }
  const streamIndex = Number(values.get("--stream-index"));
  const chunkSeconds = values.has("--chunk-seconds")
    ? Number(values.get("--chunk-seconds"))
    : DEFAULT_CHUNK_SECONDS;
  return {
    mode: "prepare",
    sourcePath: values.get("--source"),
    streamIndex,
    outputDirectory: values.get("--output-dir"),
    chunkSeconds,
    skipDigitalSilence,
  };
}

export function audioTrackPrepareUsage() {
  return [
    "Usage:",
    "  node AudioTrackPrepare.mjs --list-tracks <absolute-source>",
    "  node AudioTrackPrepare.mjs --source <absolute-source> "
      + "--stream-index <index> --output-dir <absolute-new-directory> "
      + "[--chunk-seconds 30] [--skip-digital-silence]",
    "",
    "The fixed local FFmpeg/FFprobe paths and SHA-256 identities are built in.",
    "Preparation writes a zero-origin 16 kHz mono PCM selected-track.wav,",
    "exact-frame WAV chunks, merge-input.json and PREPARED.json.",
    "--skip-digital-silence skips whisper only for chunks whose every PCM16",
    "sample is exactly zero; their WAVs remain on disk for provenance.",
  ].join("\n");
}

async function main(argv) {
  let options;
  try {
    options = parseAudioTrackPrepareArguments(argv);
  } catch (error) {
    console.error(JSON.stringify({
      status: "error",
      code: error.code,
      message: error.message,
    }));
    console.error(audioTrackPrepareUsage());
    return 2;
  }
  if (options.mode === "help") {
    console.log(audioTrackPrepareUsage());
    return 0;
  }

  const controller = new AbortController();
  const abort = () => controller.abort();
  process.once("SIGINT", abort);
  process.once("SIGTERM", abort);
  try {
    if (options.mode === "list") {
      console.log(JSON.stringify(
        await listAudioTracks(options.sourcePath, {
          signal: controller.signal,
        }),
      ));
    } else {
      console.log(JSON.stringify(
        await prepareAudioTrack({
          sourcePath: options.sourcePath,
          streamIndex: options.streamIndex,
          outputDirectory: options.outputDirectory,
          chunkSeconds: options.chunkSeconds,
          skipDigitalSilence: options.skipDigitalSilence,
          signal: controller.signal,
        }),
      ));
    }
    return 0;
  } catch (error) {
    const failure = {
      status: "error",
      code: error.code ?? "audio_track_prepare_failed",
      message: error.message,
    };
    if (error.cleanup !== undefined) failure.cleanup = error.cleanup;
    console.error(JSON.stringify(failure));
    return error.code === "audio_prepare_cancelled" ? 130 : 3;
  } finally {
    process.removeListener("SIGINT", abort);
    process.removeListener("SIGTERM", abort);
  }
}

if (
  process.argv[1]
  && path.resolve(process.argv[1]) === path.resolve(scriptPath)
) {
  process.exitCode = await main(process.argv.slice(2));
}
