export function createGenerationGate() {
  let generation = 0;
  return {
    begin() {
      generation += 1;
      return generation;
    },
    current() {
      return generation;
    },
    isCurrent(candidate) {
      return candidate === generation;
    },
  };
}

const pendingMetadataSeeks = new WeakMap();
const SHA256_CHUNK_BYTES = 1024 * 1024;
const SHA256_K = new Uint32Array([
  0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5,
  0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
  0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3,
  0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
  0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc,
  0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
  0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7,
  0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
  0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13,
  0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
  0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3,
  0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
  0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5,
  0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
  0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208,
  0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
]);

function rotateRight(value, bits) {
  return ((value >>> bits) | (value << (32 - bits))) >>> 0;
}

function createIncrementalSha256() {
  const state = new Uint32Array([
    0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
    0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19,
  ]);
  const buffer = new Uint8Array(64);
  const words = new Uint32Array(64);
  let bufferLength = 0;
  let totalBytes = 0n;
  let finished = false;

  function processBlock(bytes, offset) {
    for (let index = 0; index < 16; index += 1) {
      const position = offset + index * 4;
      words[index] = (
        (bytes[position] << 24)
        | (bytes[position + 1] << 16)
        | (bytes[position + 2] << 8)
        | bytes[position + 3]
      ) >>> 0;
    }
    for (let index = 16; index < 64; index += 1) {
      const previous15 = words[index - 15];
      const previous2 = words[index - 2];
      const sigma0 = (
        rotateRight(previous15, 7)
        ^ rotateRight(previous15, 18)
        ^ (previous15 >>> 3)
      ) >>> 0;
      const sigma1 = (
        rotateRight(previous2, 17)
        ^ rotateRight(previous2, 19)
        ^ (previous2 >>> 10)
      ) >>> 0;
      words[index] = (
        words[index - 16]
        + sigma0
        + words[index - 7]
        + sigma1
      ) >>> 0;
    }

    let a = state[0];
    let b = state[1];
    let c = state[2];
    let d = state[3];
    let e = state[4];
    let f = state[5];
    let g = state[6];
    let h = state[7];
    for (let index = 0; index < 64; index += 1) {
      const sum1 = (
        rotateRight(e, 6)
        ^ rotateRight(e, 11)
        ^ rotateRight(e, 25)
      ) >>> 0;
      const choice = ((e & f) ^ (~e & g)) >>> 0;
      const temporary1 = (
        h
        + sum1
        + choice
        + SHA256_K[index]
        + words[index]
      ) >>> 0;
      const sum0 = (
        rotateRight(a, 2)
        ^ rotateRight(a, 13)
        ^ rotateRight(a, 22)
      ) >>> 0;
      const majority = ((a & b) ^ (a & c) ^ (b & c)) >>> 0;
      const temporary2 = (sum0 + majority) >>> 0;
      h = g;
      g = f;
      f = e;
      e = (d + temporary1) >>> 0;
      d = c;
      c = b;
      b = a;
      a = (temporary1 + temporary2) >>> 0;
    }
    state[0] = (state[0] + a) >>> 0;
    state[1] = (state[1] + b) >>> 0;
    state[2] = (state[2] + c) >>> 0;
    state[3] = (state[3] + d) >>> 0;
    state[4] = (state[4] + e) >>> 0;
    state[5] = (state[5] + f) >>> 0;
    state[6] = (state[6] + g) >>> 0;
    state[7] = (state[7] + h) >>> 0;
  }

  function update(bytes) {
    if (finished) throw Error("SHA-256 state is already finalized.");
    const input = bytes instanceof Uint8Array
      ? bytes
      : new Uint8Array(bytes);
    totalBytes += BigInt(input.length);
    let offset = 0;
    if (bufferLength > 0) {
      const copied = Math.min(64 - bufferLength, input.length);
      buffer.set(input.subarray(0, copied), bufferLength);
      bufferLength += copied;
      offset = copied;
      if (bufferLength === 64) {
        processBlock(buffer, 0);
        bufferLength = 0;
      }
    }
    while (offset + 64 <= input.length) {
      processBlock(input, offset);
      offset += 64;
    }
    if (offset < input.length) {
      buffer.set(input.subarray(offset), 0);
      bufferLength = input.length - offset;
    }
  }

  function digest() {
    if (finished) throw Error("SHA-256 state is already finalized.");
    finished = true;
    const paddingLength = bufferLength < 56
      ? 56 - bufferLength
      : 120 - bufferLength;
    const tail = new Uint8Array(bufferLength + paddingLength + 8);
    tail.set(buffer.subarray(0, bufferLength), 0);
    tail[bufferLength] = 0x80;
    const view = new DataView(
      tail.buffer,
      tail.byteOffset + tail.length - 8,
      8,
    );
    view.setBigUint64(0, totalBytes * 8n, false);
    for (let offset = 0; offset < tail.length; offset += 64) {
      processBlock(tail, offset);
    }
    const output = new Uint8Array(32);
    const outputView = new DataView(output.buffer);
    for (let index = 0; index < state.length; index += 1) {
      outputView.setUint32(index * 4, state[index], false);
    }
    return output;
  }

  return {update, digest};
}

function audioVerificationCancelled() {
  const error = new Error("Audio identity verification was cancelled.");
  error.name = "AbortError";
  error.code = "audio_identity_verification_cancelled";
  return error;
}

export async function hashFileSha256(
  file,
  {
    chunkBytes = SHA256_CHUNK_BYTES,
    signal = undefined,
  } = {},
) {
  if (
    !file
    || typeof file.slice !== "function"
    || !Number.isSafeInteger(Number(file.size))
    || Number(file.size) < 0
  ) {
    throw Error("A finite local File with slice() is required.");
  }
  if (!Number.isSafeInteger(chunkBytes) || chunkBytes <= 0) {
    throw Error("chunkBytes must be a positive safe integer.");
  }
  const size = Number(file.size);
  const boundedChunkBytes = Math.min(
    chunkBytes,
    SHA256_CHUNK_BYTES,
  );
  const hash = createIncrementalSha256();
  let offset = 0;
  while (offset < size) {
    if (signal?.aborted) throw audioVerificationCancelled();
    const end = Math.min(size, offset + boundedChunkBytes);
    const bytes = new Uint8Array(
      await file.slice(offset, end).arrayBuffer(),
    );
    if (bytes.length !== end - offset) {
      throw Error("The local audio File returned an unexpected chunk length.");
    }
    if (signal?.aborted) throw audioVerificationCancelled();
    hash.update(bytes);
    offset = end;
  }
  if (signal?.aborted) throw audioVerificationCancelled();
  return [...hash.digest()]
    .map((value) => value.toString(16).padStart(2, "0"))
    .join("");
}

export function cancelDeferredAudioSeek(audio) {
  const pending = pendingMetadataSeeks.get(audio);
  if (!pending) return;
  audio.removeEventListener?.("loadedmetadata", pending);
  pendingMetadataSeeks.delete(audio);
}

export function captureExportSnapshot({
  sourceFile,
  sourceBase64,
  template,
  format,
  generation,
}) {
  if (
    !sourceFile
    || typeof sourceFile.name !== "string"
    || !sourceBase64
    || !template
    || !Number.isSafeInteger(generation)
    || generation < 1
  ) {
    throw Error("A current segments selection is required before export.");
  }
  return {
    generation,
    sourceName: sourceFile.name,
    sourceBase64,
    corrections: JSON.parse(JSON.stringify(template)),
    format: String(format),
  };
}

export function seekAudioToSegment(
  audio,
  startMs,
  {isCurrent = () => true} = {},
) {
  if (!Number.isSafeInteger(startMs) || startMs < 0) {
    throw Error("Segment startMs must be a nonnegative safe integer.");
  }
  const seconds = startMs / 1000;
  cancelDeferredAudioSeek(audio);
  const apply = () => {
    if (!isCurrent()) return;
    audio.currentTime = seconds;
  };
  if (audio.readyState === 0) {
    if (typeof audio.addEventListener !== "function") {
      throw Error("Audio metadata is not ready.");
    }
    const metadataHandler = () => {
      if (pendingMetadataSeeks.get(audio) === metadataHandler) {
        pendingMetadataSeeks.delete(audio);
      }
      apply();
    };
    pendingMetadataSeeks.set(audio, metadataHandler);
    audio.addEventListener(
      "loadedmetadata",
      metadataHandler,
      {once: true},
    );
    return {seconds, deferred: true};
  }
  apply();
  return {seconds, deferred: false};
}

export function buildPlaybackSegmentIndex(corrections) {
  if (!Array.isArray(corrections)) throw Error("corrections must be an array.");
  const segments = corrections
    .map((segment) => ({
      segmentIndex: Number(segment.segmentIndex),
      startMs: Number(segment.expectedStartMs),
      endMs: Number(segment.expectedEndMs),
      text: String(segment.correctedText ?? segment.expectedText ?? ""),
      source: segment,
    }))
    .sort((left, right) =>
      left.startMs - right.startMs
      || left.endMs - right.endMs
      || left.segmentIndex - right.segmentIndex)
    .map((segment, sourceOrder) => ({...segment, sourceOrder}));
  const starts = segments.map((segment) => segment.startMs);
  const prefixMaxEnds = [];
  let maximumEnd = -Infinity;
  for (const segment of segments) {
    maximumEnd = Math.max(maximumEnd, segment.endMs);
    prefixMaxEnds.push(maximumEnd);
  }
  let treeBase = 1;
  while (treeBase < segments.length) treeBase *= 2;
  const maxEndTree = new Array(treeBase * 2).fill(-Infinity);
  for (let ordinal = 0; ordinal < segments.length; ordinal += 1) {
    maxEndTree[treeBase + ordinal] = segments[ordinal].endMs;
  }
  for (let node = treeBase - 1; node > 0; node -= 1) {
    maxEndTree[node] = Math.max(
      maxEndTree[node * 2],
      maxEndTree[node * 2 + 1],
    );
  }
  return {segments, starts, prefixMaxEnds, treeBase, maxEndTree};
}

function findRightmostEndingAfter(index, limit, currentTimeMs) {
  function search(node, left, right) {
    if (left > limit || index.maxEndTree[node] <= currentTimeMs) return -1;
    if (left === right) return left;
    const middle = Math.floor((left + right) / 2);
    const rightResult = search(node * 2 + 1, middle + 1, right);
    if (rightResult >= 0) return rightResult;
    return search(node * 2, left, middle);
  }
  return search(1, 0, index.treeBase - 1);
}

export function locatePlaybackSegment(index, currentTimeMs) {
  if (
    !index
    || !Array.isArray(index.segments)
    || !Number.isFinite(currentTimeMs)
  ) return null;
  let low = 0;
  let high = index.starts.length - 1;
  let latestStart = -1;
  while (low <= high) {
    const middle = Math.floor((low + high) / 2);
    if (index.starts[middle] <= currentTimeMs) {
      latestStart = middle;
      low = middle + 1;
    } else {
      high = middle - 1;
    }
  }
  if (latestStart < 0) return null;
  const latest = index.segments[latestStart];
  if (latest.endMs > currentTimeMs) return latest;
  if (index.prefixMaxEnds[latestStart] <= currentTimeMs) return null;
  const ordinal = findRightmostEndingAfter(
    index,
    latestStart,
    currentTimeMs,
  );
  return ordinal < 0 ? null : index.segments[ordinal];
}

export function playbackSegmentText(segment) {
  const text = String(
    segment?.source?.correctedText
      ?? segment?.source?.expectedText
      ?? segment?.text
      ?? "",
  ).trim();
  return text.length > 0 ? text : "无可显示文字";
}

export function playbackSegmentIsEmpty(segment) {
  return String(
    segment?.source?.correctedText
      ?? segment?.source?.expectedText
      ?? segment?.text
      ?? "",
  ).trim().length === 0;
}

export function normalizeKeyword(value) {
  if (typeof value !== "string") {
    throw Error("Keyword must be text.");
  }
  const keyword = value.trim().toLocaleLowerCase();
  if (keyword.length === 0) {
    throw Error("Keyword is required.");
  }
  return keyword;
}

export function findKeywordMatches(corrections, value) {
  if (!Array.isArray(corrections)) {
    throw Error("corrections must be an array.");
  }
  const keyword = normalizeKeyword(value);
  const matches = [];
  for (const segment of corrections) {
    const text = String(
      segment?.correctedText
      ?? segment?.expectedText
      ?? "",
    ).trim();
    if (!text.toLocaleLowerCase().includes(keyword)) continue;
    matches.push({
      segmentIndex: Number(segment.segmentIndex),
      startMs: Number(segment.expectedStartMs),
      endMs: Number(segment.expectedEndMs),
      text,
    });
  }
  return matches;
}

export function selectKeywordMatch(matches, currentOrdinal, direction) {
  if (!Array.isArray(matches)) {
    throw Error("matches must be an array.");
  }
  if (direction !== 1 && direction !== -1) {
    throw Error("Keyword direction must be next or previous.");
  }
  if (matches.length === 0) return -1;
  if (currentOrdinal < 0) {
    return direction > 0 ? 0 : matches.length - 1;
  }
  const candidate = currentOrdinal + direction;
  return candidate >= 0 && candidate < matches.length
    ? candidate
    : -1;
}

export function bytesToBase64(bytes) {
  let binary = "";
  const chunkSize = 0x8000;
  for (let offset = 0; offset < bytes.length; offset += chunkSize) {
    binary += String.fromCharCode(
      ...bytes.subarray(offset, Math.min(bytes.length, offset + chunkSize)),
    );
  }
  return btoa(binary);
}

export function safeDownloadStem(name) {
  const stem = String(name ?? "transcript")
    .replace(/\.[^.]+$/u, "")
    .replace(/[<>:"/\\|?*\u0000-\u001f]/gu, "-")
    .replace(/^\.+|\.+$/gu, "")
    .slice(0, 80);
  return stem.length > 0 ? stem : "transcript";
}
