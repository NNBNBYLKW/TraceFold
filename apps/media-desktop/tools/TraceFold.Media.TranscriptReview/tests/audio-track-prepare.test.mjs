#!/usr/bin/env node

import assert from "node:assert/strict";
import { createHash, randomBytes } from "node:crypto";
import { spawnSync } from "node:child_process";
import { promises as fs } from "node:fs";
import os from "node:os";
import path from "node:path";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  AUDIO_TRACK_PREPARE_KIND,
  FIXED_FFMPEG,
  FIXED_FFPROBE,
  LOCAL_INPUT_PROTOCOL_ARGUMENTS,
  NORMALIZED_CHANNELS,
  NORMALIZED_SAMPLE_RATE,
  cleanupOwnedStaging,
  listAudioTracks,
  openExclusiveOwnedFile,
  parseAudioTrackPrepareArguments,
  prepareAudioTrack,
  readPcmWavLayout,
  verifyFixedAudioTools,
  writeChunk,
  writeJsonExclusive,
} from "../AudioTrackPrepare.mjs";
import {
  SIMPLE_MERGE_INPUT_KIND,
} from "../WhisperSegmentTimelineMerge.mjs";
import { createTranscriptReviewServer } from "../TranscriptReviewServer.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const prepareCli = path.join(here, "../AudioTrackPrepare.mjs");
const mergeCli = path.join(here, "../WhisperSegmentTimelineMerge.mjs");
const webRoot = path.join(here, "../web");

let fixtureRoot;
let sourcePath;
let singleTrackPath;
let preparedDirectory;
let prepared;
let mergeInput;

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

async function sha256File(filePath) {
  const digest = createHash("sha256");
  const handle = await fs.open(filePath, "r");
  try {
    const buffer = Buffer.allocUnsafe(1024 * 1024);
    let position = 0;
    const stat = await handle.stat();
    while (position < stat.size) {
      const { bytesRead } = await handle.read(
        buffer,
        0,
        Math.min(buffer.length, stat.size - position),
        position,
      );
      if (bytesRead === 0) throw new Error("Unexpected end of file.");
      digest.update(buffer.subarray(0, bytesRead));
      position += bytesRead;
    }
  } finally {
    await handle.close();
  }
  return digest.digest("hex");
}

function run(command, args, options = {}) {
  const result = spawnSync(command, args, {
    cwd: options.cwd ?? fixtureRoot,
    encoding: "utf8",
    timeout: options.timeout ?? 60_000,
    windowsHide: true,
    maxBuffer: 8 * 1024 * 1024,
  });
  if (result.error) throw result.error;
  return result;
}

function runNode(args, options = {}) {
  return run(process.execPath, args, options);
}

function parseCliJson(result) {
  return JSON.parse((result.stdout || result.stderr).trim());
}

function writeJson(filePath, value) {
  return fs.writeFile(
    filePath,
    `${JSON.stringify(value, null, 2)}\n`,
    { flag: "wx", encoding: "utf8" },
  );
}

function whisperDocument(segments) {
  return {
    transcription: segments.map((segment) => ({
      offsets: {
        from: segment.from,
        to: segment.to,
      },
      text: segment.text,
    })),
    params: {
      translate: false,
    },
  };
}

async function readMonoPcm16(filePath, byteCount) {
  const layout = await readPcmWavLayout(filePath);
  const count = Math.min(byteCount, layout.dataBytes);
  const handle = await fs.open(filePath, "r");
  try {
    const bytes = Buffer.alloc(count);
    const { bytesRead } = await handle.read(
      bytes,
      0,
      bytes.length,
      layout.dataOffset,
    );
    assert.equal(bytesRead, bytes.length);
    return {
      layout,
      samples: new Int16Array(
        bytes.buffer,
        bytes.byteOffset,
        bytes.length / 2,
      ),
    };
  } finally {
    await handle.close();
  }
}

function zeroCrossingFrequency(samples, sampleRate) {
  let crossings = 0;
  let previousSign = 0;
  for (const sample of samples) {
    const sign = Math.sign(sample);
    if (sign === 0) continue;
    if (previousSign !== 0 && sign !== previousSign) crossings += 1;
    previousSign = sign;
  }
  return (crossings * sampleRate) / (2 * samples.length);
}

async function writePcm16MonoWav(filePath, samples) {
  const dataBytes = samples.length * 2;
  const bytes = Buffer.alloc(44 + dataBytes);
  bytes.write("RIFF", 0, "ascii");
  bytes.writeUInt32LE(36 + dataBytes, 4);
  bytes.write("WAVE", 8, "ascii");
  bytes.write("fmt ", 12, "ascii");
  bytes.writeUInt32LE(16, 16);
  bytes.writeUInt16LE(1, 20);
  bytes.writeUInt16LE(1, 22);
  bytes.writeUInt32LE(NORMALIZED_SAMPLE_RATE, 24);
  bytes.writeUInt32LE(NORMALIZED_SAMPLE_RATE * 2, 28);
  bytes.writeUInt16LE(2, 32);
  bytes.writeUInt16LE(16, 34);
  bytes.write("data", 36, "ascii");
  bytes.writeUInt32LE(dataBytes, 40);
  for (let index = 0; index < samples.length; index += 1) {
    bytes.writeInt16LE(samples[index], 44 + index * 2);
  }
  await fs.writeFile(filePath, bytes, { flag: "wx" });
}

before(async () => {
  const requestedRoot =
    process.env.TRACEFOLD_AUDIO_TRACK_PREPARE_FIXTURE_ROOT;
  if (requestedRoot) {
    assert.equal(path.isAbsolute(requestedRoot), true);
    await fs.mkdir(requestedRoot, { recursive: true });
    fixtureRoot = path.join(
      requestedRoot,
      `audio-track-prepare-${randomBytes(8).toString("hex")}`,
    );
    await fs.mkdir(fixtureRoot);
  } else {
    fixtureRoot = await fs.mkdtemp(
      path.join(os.tmpdir(), "tracefold-audio-track-prepare-"),
    );
  }

  sourcePath = path.join(fixtureRoot, "dual-track.mkv");
  singleTrackPath = path.join(fixtureRoot, "single-track.wav");
  const singleGenerated = run(FIXED_FFMPEG.path, [
    "-nostdin",
    "-hide_banner",
    "-v", "error",
    "-f", "lavfi",
    "-i", "sine=frequency=500:sample_rate=48000:duration=2.0000625",
    "-c:a", "pcm_s16le",
    "-n",
    singleTrackPath,
  ]);
  assert.equal(singleGenerated.status, 0, singleGenerated.stderr);
  const generated = run(FIXED_FFMPEG.path, [
    "-nostdin",
    "-hide_banner",
    "-v", "error",
    "-f", "lavfi",
    "-i", "color=c=black:s=64x64:r=5:d=8",
    "-f", "lavfi",
    "-i", "sine=frequency=330:sample_rate=48000:duration=7.2500625",
    "-itsoffset", "1.25",
    "-f", "lavfi",
    "-i", "sine=frequency=1000:sample_rate=48000:duration=6.0000625",
    "-map", "0:v:0",
    "-map", "1:a:0",
    "-map", "2:a:0",
    "-c:v", "mpeg4",
    "-q:v", "5",
    "-c:a", "pcm_s16le",
    "-metadata:s:a:0", "language=eng",
    "-metadata:s:a:0", "title=First tone",
    "-metadata:s:a:1", "language=zho",
    "-metadata:s:a:1", "title=Second tone",
    "-t", "7.2500625",
    "-n",
    sourcePath,
  ]);
  assert.equal(generated.status, 0, generated.stderr);

  preparedDirectory = path.join(fixtureRoot, "prepared");
});

after(async () => {
  if (!process.env.TRACEFOLD_AUDIO_TRACK_PREPARE_FIXTURE_ROOT) {
    await fs.rm(fixtureRoot, { recursive: true, force: true });
  } else {
    console.log(JSON.stringify({ preservedFixtureRoot: fixtureRoot }));
  }
});

test("track discovery exposes actual audio streams, labels and PTS", async () => {
  const tools = await verifyFixedAudioTools();
  assert.equal(tools.ffmpeg.sha256, FIXED_FFMPEG.sha256);
  assert.equal(tools.ffprobe.sha256, FIXED_FFPROBE.sha256);
  assert.deepEqual(
    LOCAL_INPUT_PROTOCOL_ARGUMENTS,
    ["-protocol_whitelist", "file"],
  );
  await assert.rejects(
    listAudioTracks(String.raw`\\server\share\source.wav`),
    { code: "audio_source_not_local" },
  );

  const cli = runNode([prepareCli, "--list-tracks", sourcePath]);
  assert.equal(cli.status, 0, cli.stderr);
  const listed = parseCliJson(cli);
  assert.equal(listed.audioTrackCount, 2);
  assert.equal(listed.source.hasVideo, true);
  assert.deepEqual(
    listed.audioTracks.map((track) => ({
      ordinal: track.audioTrackOrdinal,
      language: track.language,
      title: track.title,
      state: track.displayNameState,
    })),
    [
      {
        ordinal: 1,
        language: "eng",
        title: "First tone",
        state: "provided",
      },
      {
        ordinal: 2,
        language: "zho",
        title: "Second tone",
        state: "provided",
      },
    ],
  );
  const second = listed.audioTracks[1];
  assert.ok(second.startTimeSeconds >= 1.2);
});

test("global stream index zero is a valid audio selection", async () => {
  const listed = await listAudioTracks(singleTrackPath);
  assert.equal(listed.audioTrackCount, 1);
  assert.equal(listed.audioTracks[0].streamIndex, 0);

  const outputDirectory = path.join(fixtureRoot, "single-prepared");
  const result = runNode([
    prepareCli,
    "--source", singleTrackPath,
    "--stream-index", "0",
    "--output-dir", outputDirectory,
    "--chunk-seconds", "2",
  ]);
  assert.equal(result.status, 0, result.stderr);
  const summary = parseCliJson(result);
  assert.equal(summary.selectedTrack.streamIndex, 0);
  assert.equal(summary.chunkCount, 2);
  const layout = await readPcmWavLayout(
    path.join(outputDirectory, "selected-track.wav"),
  );
  assert.equal(layout.frameCount, 32_001);
  const merge = JSON.parse(await fs.readFile(
    path.join(outputDirectory, "merge-input.json"),
    "utf8",
  ));
  assert.deepEqual(
    merge.chunks.map((chunk) => [chunk.offsetMs, chunk.lengthMs]),
    [[0, 2_000], [2_000, 1]],
  );
});

test("owned staging cleanup preserves foreign siblings and reports partial cleanup", async () => {
  const outsideSibling = path.join(
    fixtureRoot,
    "outside-cleanup-sibling.txt",
  );
  await fs.writeFile(outsideSibling, "must remain\n", {
    flag: "wx",
  });

  const cleanRoot = path.join(fixtureRoot, "clean.partial-owned");
  const cleanChunks = path.join(cleanRoot, "chunks");
  const cleanWhisper = path.join(cleanRoot, "whisper");
  const cleanNormalized = path.join(cleanRoot, "selected-track.wav");
  const cleanChunk = path.join(cleanChunks, "chunk-00000.wav");
  await fs.mkdir(cleanRoot);
  await fs.mkdir(cleanChunks);
  await fs.mkdir(cleanWhisper);
  await fs.writeFile(cleanNormalized, "owned-normalized");
  await fs.writeFile(cleanChunk, "owned-chunk");
  const cleanResult = await cleanupOwnedStaging({
    stagingDirectory: cleanRoot,
    ownedFiles: [cleanNormalized, cleanChunk],
    ownedDirectories: [cleanChunks, cleanWhisper],
  });
  assert.equal(cleanResult.complete, true);
  assert.equal(
    await fs.stat(cleanRoot).then(() => true, () => false),
    false,
  );
  assert.equal(await fs.readFile(outsideSibling, "utf8"), "must remain\n");

  const partialRoot = path.join(fixtureRoot, "partial.partial-owned");
  const partialChunks = path.join(partialRoot, "chunks");
  const partialWhisper = path.join(partialRoot, "whisper");
  const partialKnown = path.join(partialRoot, "selected-track.wav");
  const partialKnownChunk = path.join(partialChunks, "chunk-00000.wav");
  const foreignRootFile = path.join(partialRoot, "foreign-root.txt");
  const foreignChunkFile = path.join(partialChunks, "foreign-chunk.txt");
  await fs.mkdir(partialRoot);
  await fs.mkdir(partialChunks);
  await fs.mkdir(partialWhisper);
  await fs.writeFile(partialKnown, "owned-normalized");
  await fs.writeFile(partialKnownChunk, "owned-chunk");
  await fs.writeFile(foreignRootFile, "foreign-root");
  await fs.writeFile(foreignChunkFile, "foreign-chunk");
  const partialResult = await cleanupOwnedStaging({
    stagingDirectory: partialRoot,
    ownedFiles: [partialKnown, partialKnownChunk],
    ownedDirectories: [partialChunks, partialWhisper],
  });
  assert.equal(partialResult.complete, false);
  assert.deepEqual(partialResult.failures, []);
  assert.deepEqual(partialResult.preservedPaths, [
    "",
    "chunks",
    "chunks/foreign-chunk.txt",
    "foreign-root.txt",
  ]);
  assert.equal(
    await fs.stat(partialKnown).then(() => true, () => false),
    false,
  );
  assert.equal(
    await fs.stat(partialKnownChunk).then(() => true, () => false),
    false,
  );
  assert.equal(await fs.readFile(foreignRootFile, "utf8"), "foreign-root");
  assert.equal(await fs.readFile(foreignChunkFile, "utf8"), "foreign-chunk");
  assert.equal(
    await fs.stat(partialWhisper).then(() => true, () => false),
    false,
  );
  assert.equal(await fs.readFile(outsideSibling, "utf8"), "must remain\n");

  const lockedRoot = path.join(fixtureRoot, "locked.partial-owned");
  const lockedFile = path.join(lockedRoot, "selected-track.wav");
  await fs.mkdir(lockedRoot);
  await fs.writeFile(lockedFile, "locked-owned-content");
  const lockedFs = {
    unlink: async (target) => {
      if (path.resolve(target) === path.resolve(lockedFile)) {
        const error = new Error("injected lock");
        error.code = "EBUSY";
        throw error;
      }
      return fs.unlink(target);
    },
    rmdir: (target) => fs.rmdir(target),
    readdir: (target, options) => fs.readdir(target, options),
  };
  const lockedResult = await cleanupOwnedStaging({
    stagingDirectory: lockedRoot,
    ownedFiles: [lockedFile],
    ownedDirectories: [],
    fileSystem: lockedFs,
  });
  assert.equal(lockedResult.complete, false);
  assert.deepEqual(lockedResult.failures, [
    {
      path: "selected-track.wav",
      code: "EBUSY",
    },
  ]);
  assert.deepEqual(lockedResult.preservedPaths, [
    "",
    "selected-track.wav",
  ]);
  assert.equal(await fs.readFile(lockedFile, "utf8"), "locked-owned-content");
  assert.equal(await fs.readFile(outsideSibling, "utf8"), "must remain\n");
});

test("exclusive output refusal never registers or changes a foreign marker", async () => {
  const boundaryRoot = path.join(fixtureRoot, "exclusive-flight");
  await fs.mkdir(boundaryRoot);

  const newlyOwned = path.join(boundaryRoot, "newly-owned.txt");
  const registeredNewlyOwned = new Set();
  const newlyOwnedHandle = await openExclusiveOwnedFile(
    newlyOwned,
    () => registeredNewlyOwned.add(newlyOwned),
  );
  try {
    assert.equal(registeredNewlyOwned.size, 1);
    await newlyOwnedHandle.writeFile("owned\n", { encoding: "utf8" });
    await newlyOwnedHandle.sync();
  } finally {
    await newlyOwnedHandle.close();
  }
  assert.equal(await fs.readFile(newlyOwned, "utf8"), "owned\n");

  const jsonMarker = path.join(boundaryRoot, "merge-input.json");
  const jsonMarkerBytes = Buffer.from("foreign-json-marker\n", "utf8");
  await fs.writeFile(jsonMarker, jsonMarkerBytes, { flag: "wx" });
  const registeredJson = new Set();
  await assert.rejects(
    writeJsonExclusive(
      jsonMarker,
      { owned: "must-not-replace-foreign" },
      () => registeredJson.add(jsonMarker),
    ),
    { code: "EEXIST" },
  );
  assert.equal(registeredJson.size, 0);
  assert.deepEqual(await fs.readFile(jsonMarker), jsonMarkerBytes);

  const sourceBytes = path.join(boundaryRoot, "pcm-source.bin");
  await fs.writeFile(sourceBytes, Buffer.from([1, 0]), { flag: "wx" });
  const sourceHandle = await fs.open(sourceBytes, "r");
  try {
    const chunkMarker = path.join(boundaryRoot, "chunk-00000.wav");
    const chunkMarkerBytes = Buffer.from(
      "foreign-chunk-marker\n",
      "utf8",
    );
    await fs.writeFile(chunkMarker, chunkMarkerBytes, { flag: "wx" });
    const registeredChunks = new Set();
    await assert.rejects(
      writeChunk(
        sourceHandle,
        0,
        chunkMarker,
        1,
        {
          channels: 1,
          bitsPerSample: 16,
          sampleRate: 16_000,
          blockAlign: 2,
        },
        undefined,
        () => registeredChunks.add(chunkMarker),
      ),
      { code: "EEXIST" },
    );
    assert.equal(registeredChunks.size, 0);
    assert.deepEqual(await fs.readFile(chunkMarker), chunkMarkerBytes);
  } finally {
    await sourceHandle.close();
  }

  const normalizedMarker = path.join(boundaryRoot, "selected-track.wav");
  const normalizedMarkerBytes = Buffer.from(
    "foreign-normalized-marker\n",
    "utf8",
  );
  await fs.writeFile(normalizedMarker, normalizedMarkerBytes, {
    flag: "wx",
  });
  const registeredNormalized = new Set();
  await assert.rejects(
    openExclusiveOwnedFile(
      normalizedMarker,
      () => registeredNormalized.add(normalizedMarker),
    ),
    { code: "EEXIST" },
  );
  assert.equal(registeredNormalized.size, 0);
  assert.deepEqual(
    await fs.readFile(normalizedMarker),
    normalizedMarkerBytes,
  );
});

test("selected second track becomes exact-frame WAV chunks and merge input", async () => {
  const sourceHashBefore = await sha256File(sourcePath);
  const listed = await listAudioTracks(sourcePath);
  const second = listed.audioTracks.find(
    (track) => track.title === "Second tone",
  );
  assert.ok(second);

  const result = runNode([
    prepareCli,
    "--source", sourcePath,
    "--stream-index", String(second.streamIndex),
    "--output-dir", preparedDirectory,
    "--chunk-seconds", "3",
  ]);
  assert.equal(result.status, 0, result.stderr);
  const summary = parseCliJson(result);
  assert.equal(summary.chunkCount, 3);

  prepared = JSON.parse(await fs.readFile(
    path.join(preparedDirectory, "PREPARED.json"),
    "utf8",
  ));
  mergeInput = JSON.parse(await fs.readFile(
    path.join(preparedDirectory, "merge-input.json"),
    "utf8",
  ));
  const mergeInputText = await fs.readFile(
    path.join(preparedDirectory, "merge-input.json"),
    "utf8",
  );
  const preparedText = await fs.readFile(
    path.join(preparedDirectory, "PREPARED.json"),
    "utf8",
  );
  assert.doesNotMatch(mergeInputText, /\.partial-/u);
  assert.doesNotMatch(preparedText, /\.partial-/u);
  assert.equal(
    mergeInput.audioPath,
    path.join(preparedDirectory, "selected-track.wav"),
  );
  assert.equal(
    prepared.normalizedAudio.path,
    path.join(preparedDirectory, "selected-track.wav"),
  );
  assert.equal(
    prepared.mergeInputPath,
    path.join(preparedDirectory, "merge-input.json"),
  );
  assert.equal(
    prepared.whisperOutputsDirectory,
    path.join(preparedDirectory, "whisper"),
  );
  assert.deepEqual(
    mergeInput.chunks.map((chunk) => chunk.path),
    prepared.chunks.map((chunk) => chunk.whisperInput),
  );
  for (const chunk of mergeInput.chunks) {
    assert.equal(
      path.dirname(chunk.path),
      path.join(preparedDirectory, "whisper"),
    );
  }
  const normalizedPath = path.join(
    preparedDirectory,
    "selected-track.wav",
  );
  const normalizedLayout = await readPcmWavLayout(normalizedPath);
  const normalizedFileHandle = await fs.open(normalizedPath, "r");
  try {
    const riffSize = Buffer.alloc(4);
    const dataHeader = Buffer.alloc(8);
    const riffRead = await normalizedFileHandle.read(
      riffSize,
      0,
      riffSize.length,
      4,
    );
    const dataRead = await normalizedFileHandle.read(
      dataHeader,
      0,
      dataHeader.length,
      normalizedLayout.dataOffset - 8,
    );
    assert.equal(riffRead.bytesRead, 4);
    assert.equal(dataRead.bytesRead, 8);
    assert.equal(riffSize.readUInt32LE(0), normalizedLayout.lengthBytes - 8);
    assert.equal(dataHeader.toString("ascii", 0, 4), "data");
    assert.equal(
      dataHeader.readUInt32LE(4),
      normalizedLayout.dataBytes,
    );
  } finally {
    await normalizedFileHandle.close();
  }

  assert.equal(prepared.kind, AUDIO_TRACK_PREPARE_KIND);
  assert.equal(prepared.selection.title, "Second tone");
  assert.equal(prepared.selection.language, "zho");
  assert.deepEqual(prepared.inputProtocolPolicy, {
    allowedProtocols: ["file"],
    ffprobeArguments: ["-protocol_whitelist", "file", "<source>"],
    ffmpegInputArguments: [
      "-protocol_whitelist",
      "file",
      "-i",
      "<source>",
    ],
    ffmpegOutputArguments: [
      "-protocol_whitelist",
      "pipe",
      "-f",
      "wav",
      "pipe:1",
    ],
    normalizedOutputOwnership:
      "exclusive-create-before-ffmpeg-pipe",
  });
  assert.equal(prepared.timeline.videoPtsPreserved, false);
  assert.equal(prepared.timeline.sourceLeadingAudioGapPreserved, false);
  assert.ok(prepared.timeline.selectedAudioStartTimeSeconds >= 1.2);
  assert.equal(normalizedLayout.sampleRate, NORMALIZED_SAMPLE_RATE);
  assert.equal(normalizedLayout.channels, NORMALIZED_CHANNELS);
  assert.equal(normalizedLayout.frameCount, 96_001);
  assert.equal(prepared.normalizedAudio.durationMs, 6_001);
  assert.equal(mergeInput.kind, SIMPLE_MERGE_INPUT_KIND);
  assert.equal(mergeInput.audioDurationMs, 6_001);
  assert.deepEqual(
    mergeInput.chunks.map((chunk) => [
      chunk.offsetMs,
      chunk.lengthMs,
    ]),
    [
      [0, 3_000],
      [3_000, 3_000],
      [6_000, 1],
    ],
  );
  assert.deepEqual(
    prepared.chunks.map((chunk) => chunk.frameCount),
    [48_000, 48_000, 1],
  );
  assert.equal(prepared.millisecondMapping.chunkStart,
    "floor-to-ms");
  assert.equal(prepared.millisecondMapping.chunkDuration,
    "ceil-to-at-least-1-ms");

  const chunkLayouts = [];
  for (const chunk of prepared.chunks) {
    chunkLayouts.push(await readPcmWavLayout(
      path.join(preparedDirectory, "chunks", chunk.fileName),
    ));
  }
  assert.deepEqual(
    chunkLayouts.map((chunk) => chunk.frameCount),
    [48_000, 48_000, 1],
  );
  assert.equal(
    chunkLayouts.reduce((sum, chunk) => sum + chunk.frameCount, 0),
    normalizedLayout.frameCount,
  );
  for (let index = 0; index < prepared.chunks.length; index += 1) {
    const chunk = prepared.chunks[index];
    assert.equal(chunk.startFrame, index * 48_000);
    assert.equal(
      chunk.startFrame + chunk.frameCount,
      Math.min((index + 1) * 48_000, normalizedLayout.frameCount),
    );
  }

  const sampled = await readMonoPcm16(
    normalizedPath,
    NORMALIZED_SAMPLE_RATE * 2,
  );
  const frequency = zeroCrossingFrequency(
    sampled.samples,
    NORMALIZED_SAMPLE_RATE,
  );
  assert.ok(
    frequency > 800 && frequency < 1_200,
    `Expected the second 1000 Hz track, measured ${frequency} Hz.`,
  );
  const firstChunk = await readMonoPcm16(
    path.join(preparedDirectory, "chunks", "chunk-00000.wav"),
    NORMALIZED_SAMPLE_RATE * 2,
  );
  const firstChunkFrequency = zeroCrossingFrequency(
    firstChunk.samples,
    NORMALIZED_SAMPLE_RATE,
  );
  assert.ok(
    firstChunkFrequency > 800 && firstChunkFrequency < 1_200,
    `Expected the first exported chunk to preserve the second 1000 Hz track, measured ${firstChunkFrequency} Hz.`,
  );
  assert.equal(await sha256File(sourcePath), sourceHashBefore);

  const duplicate = runNode([
    prepareCli,
    "--source", sourcePath,
    "--stream-index", String(second.streamIndex),
    "--output-dir", preparedDirectory,
    "--chunk-seconds", "3",
  ]);
  assert.equal(duplicate.status, 3);
  assert.equal(parseCliJson(duplicate).code, "audio_output_exists");

  const failedOutput = path.join(fixtureRoot, "missing-stream");
  await assert.rejects(
    prepareAudioTrack({
      sourcePath,
      streamIndex: 999,
      outputDirectory: failedOutput,
      chunkSeconds: 3,
    }),
    { code: "audio_stream_not_found" },
  );
  assert.equal(
    await fs.stat(failedOutput).then(() => true, () => false),
    false,
  );

  const cancelledOutput = path.join(fixtureRoot, "cancelled");
  const controller = new AbortController();
  controller.abort();
  await assert.rejects(
    prepareAudioTrack({
      sourcePath,
      streamIndex: second.streamIndex,
      outputDirectory: cancelledOutput,
      chunkSeconds: 3,
      signal: controller.signal,
    }),
    { code: "audio_prepare_cancelled" },
  );
  assert.equal(
    await fs.stat(cancelledOutput).then(() => true, () => false),
    false,
  );

  const fakeRf64 = path.join(fixtureRoot, "unsupported-rf64.wav");
  const rf64Header = Buffer.alloc(12);
  rf64Header.write("RF64", 0, "ascii");
  rf64Header.write("WAVE", 8, "ascii");
  await fs.writeFile(fakeRf64, rf64Header);
  await assert.rejects(
    readPcmWavLayout(fakeRf64),
    { code: "audio_wav_rf64_unsupported" },
  );
});

test("incomplete chunk blocks merge, then complete chunks feed prepare and SRT", async () => {
  for (const [index, segment] of [
    { from: 100, to: 600, text: "第一片：合成双轨。" },
    { from: 1_000, to: 1_800, text: "第二片：全局四秒。" },
  ].entries()) {
    await writeJson(
      mergeInput.chunks[index].path,
      whisperDocument([segment]),
    );
  }

  const incompleteOutput = path.join(fixtureRoot, "incomplete-merged.json");
  const incomplete = runNode([
    mergeCli,
    "--simple-manifest",
    path.join(preparedDirectory, "merge-input.json"),
    "--output",
    incompleteOutput,
  ], { cwd: os.tmpdir() });
  assert.notEqual(incomplete.status, 0);
  assert.match(
    incomplete.stderr,
    /chunk_input_unreadable|manifest_unreadable/u,
  );
  assert.equal(
    await fs.stat(incompleteOutput).then(() => true, () => false),
    false,
  );

  await writeJson(
    mergeInput.chunks[2].path,
    whisperDocument([
      { from: 0, to: 1, text: "尾片：单采样边界。" },
    ]),
  );
  const mergedPath = path.join(fixtureRoot, "merged.json");
  const mergedResult = runNode([
    mergeCli,
    "--simple-manifest",
    path.join(preparedDirectory, "merge-input.json"),
    "--output",
    mergedPath,
  ], { cwd: os.tmpdir() });
  assert.equal(mergedResult.status, 0, mergedResult.stderr);
  const mergedBytes = await fs.readFile(mergedPath);
  const merged = JSON.parse(mergedBytes.toString("utf8"));
  assert.deepEqual(
    merged.segments.map((segment) => [
      segment.startMs,
      segment.endMs,
      segment.text,
    ]),
    [
      [100, 600, "第一片：合成双轨。"],
      [4_000, 4_800, "第二片：全局四秒。"],
      [6_000, 6_001, "尾片：单采样边界。"],
    ],
  );
  assert.equal(
    merged.import.audio.sha256,
    await sha256File(path.join(preparedDirectory, "selected-track.wav")),
  );

  const sourceBytes = await fs.readFile(sourcePath);
  const server = createTranscriptReviewServer({ webRoot });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  try {
    const baseUrl = `http://127.0.0.1:${server.address().port}`;
    const prepareResponse = await fetch(`${baseUrl}/api/prepare`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: mergedBytes,
    });
    assert.equal(prepareResponse.status, 200);
    const preparedReview = await prepareResponse.json();
    assert.equal(preparedReview.sourceKind, "segments-v1");
    assert.equal(
      preparedReview.sourceSha256,
      sha256(mergedBytes),
    );
    preparedReview.template.corrections[1].correctedText =
      "第二片：经审阅路径确认。";

    const exportResponse = await fetch(`${baseUrl}/api/export`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        sourceBase64: mergedBytes.toString("base64"),
        corrections: preparedReview.template,
        format: "srt",
      }),
    });
    assert.equal(exportResponse.status, 200);
    const exported = await exportResponse.json();
    assert.match(
      exported.exportedText,
      /00:00:04,000 --> 00:00:04,800\n第二片：经审阅路径确认。/u,
    );
    assert.match(
      exported.exportedText,
      /00:00:06,000 --> 00:00:06,001\n尾片：单采样边界。/u,
    );
  } finally {
    await new Promise((resolve) => server.close(resolve));
  }
  assert.deepEqual(await fs.readFile(sourcePath), sourceBytes);
});

test("skip-digital-silence is opt-in and parser-aware", () => {
  const pathArguments = [
    "--source", "C:\\fixture\\source.wav",
    "--stream-index", "0",
    "--output-dir", "C:\\fixture\\output",
  ];
  assert.equal(
    parseAudioTrackPrepareArguments(pathArguments).skipDigitalSilence,
    false,
  );
  assert.equal(
    parseAudioTrackPrepareArguments([
      "--skip-digital-silence",
      ...pathArguments,
    ]).skipDigitalSilence,
    true,
  );
  assert.throws(
    () => parseAudioTrackPrepareArguments([
      "--skip-digital-silence",
      "--skip-digital-silence",
      ...pathArguments,
    ]),
    { code: "argument_duplicate" },
  );
});

test("skip-digital-silence preserves nonzero samples and original timeline", async () => {
  const mixedPath = path.join(fixtureRoot, "mixed-digital-silence.wav");
  const sampleRate = NORMALIZED_SAMPLE_RATE;
  const samples = new Int16Array(6 * sampleRate + 1);
  samples[sampleRate + 123] = 1;
  samples[3 * sampleRate + 321] = -1;
  for (let index = 0; index < sampleRate; index += 1) {
    samples[4 * sampleRate + index] = Math.round(
      10_000 * Math.sin((2 * Math.PI * 440 * index) / sampleRate),
    );
  }
  samples[6 * sampleRate] = 1;
  await writePcm16MonoWav(mixedPath, samples);
  const sourceBytes = await fs.readFile(mixedPath);

  const defaultOutput = path.join(fixtureRoot, "mixed-default");
  const defaultRun = runNode([
    prepareCli,
    "--source", mixedPath,
    "--stream-index", "0",
    "--output-dir", defaultOutput,
    "--chunk-seconds", "1",
  ]);
  assert.equal(defaultRun.status, 0, defaultRun.stderr);
  const defaultPrepared = JSON.parse(await fs.readFile(
    path.join(defaultOutput, "PREPARED.json"),
    "utf8",
  ));
  const defaultMerge = JSON.parse(await fs.readFile(
    path.join(defaultOutput, "merge-input.json"),
    "utf8",
  ));
  assert.equal(defaultPrepared.chunkCount, 7);
  assert.equal(Object.hasOwn(defaultPrepared, "silencePolicy"), false);
  assert.equal(defaultMerge.chunks.length, 7);

  const skippedOutput = path.join(fixtureRoot, "mixed-skipped");
  const skippedRun = runNode([
    prepareCli,
    "--source", mixedPath,
    "--stream-index", "0",
    "--output-dir", skippedOutput,
    "--chunk-seconds", "1",
    "--skip-digital-silence",
  ]);
  assert.equal(skippedRun.status, 0, skippedRun.stderr);
  const skippedSummary = parseCliJson(skippedRun);
  assert.equal(skippedSummary.status, "ok");
  assert.equal(skippedSummary.chunkCount, 7);
  assert.equal(skippedSummary.transcribableChunkCount, 4);
  assert.equal(skippedSummary.skippedChunkCount, 3);
  const prepared = JSON.parse(await fs.readFile(
    path.join(skippedOutput, "PREPARED.json"),
    "utf8",
  ));
  const merge = JSON.parse(await fs.readFile(
    path.join(skippedOutput, "merge-input.json"),
    "utf8",
  ));
  assert.equal(prepared.kind, AUDIO_TRACK_PREPARE_KIND);
  assert.deepEqual(prepared.silencePolicy, {
    enabled: true,
    criterion: "all-pcm16-samples-exactly-zero",
    scope: "whisper-task-only",
    fullSilentWavsRetained: true,
    skippedChunksExcludedFromWhisper: true,
    mergeInputContainsOnlyTranscribableChunks: true,
  });
  assert.equal(prepared.audioDurationMs ?? prepared.normalizedAudio.durationMs,
    6_001);
  assert.deepEqual(
    prepared.chunks.map((chunk) => chunk.index),
    [0, 1, 2, 3, 4, 5, 6],
  );
  assert.deepEqual(
    prepared.chunks.map((chunk) => chunk.includedInMergeInput),
    [false, true, false, true, true, false, true],
  );
  assert.deepEqual(
    prepared.chunks.filter((chunk) => chunk.skipReason)
      .map((chunk) => [
        chunk.index,
        chunk.skipReason,
      ]),
    [
      [0, "digital-silence-all-pcm16-samples-zero"],
      [2, "digital-silence-all-pcm16-samples-zero"],
      [5, "digital-silence-all-pcm16-samples-zero"],
    ],
  );
  assert.deepEqual(
    merge.chunks.map((chunk) => [
      chunk.offsetMs,
      chunk.lengthMs,
    ]),
    [
      [1_000, 1_000],
      [3_000, 1_000],
      [4_000, 1_000],
      [6_000, 1],
    ],
  );
  assert.equal(merge.audioDurationMs, 6_001);
  for (const chunk of prepared.chunks) {
    const plannedChunkPath = path.join(
      skippedOutput,
      "chunks",
      chunk.fileName,
    );
    assert.equal(
      await fs.stat(plannedChunkPath).then(() => true, () => false),
      true,
    );
    assert.deepEqual(chunk.sourcePcmRange, {
      startFrame: chunk.startFrame,
      endFrameExclusive: chunk.startFrame + chunk.frameCount,
      frameCount: chunk.frameCount,
      dataBytes: chunk.dataBytes,
    });
    assert.equal(chunk.reconstructedWav.persisted, false);
    assert.match(chunk.reconstructedWav.sha256, /^[a-f0-9]{64}$/u);
    assert.equal(chunk.diskChunk.persisted, true);
    assert.equal(chunk.diskChunk.path, plannedChunkPath);
    assert.equal(
      chunk.diskChunk.sha256,
      await sha256File(plannedChunkPath),
    );
    assert.equal(
      chunk.diskChunk.sha256,
      chunk.reconstructedWav.sha256,
    );
  }

  const controlledSegments = new Map([
    [1, { from: 250, to: 500, text: "第二物理片" }],
    [3, { from: 100, to: 900, text: "负脉冲片" }],
    [4, { from: 0, to: 1_000, text: "音调片" }],
    [6, { from: 0, to: 1, text: "尾帧" }],
  ]);
  for (const chunk of prepared.chunks.filter(
    (candidate) => candidate.includedInMergeInput,
  )) {
    await writeJson(
      chunk.whisperInput,
      whisperDocument([controlledSegments.get(chunk.index)]),
    );
  }
  const mixedMergedPath = path.join(fixtureRoot, "mixed-merged.json");
  const mixedMergeResult = runNode([
    mergeCli,
    "--simple-manifest",
    path.join(skippedOutput, "merge-input.json"),
    "--output",
    mixedMergedPath,
  ], { cwd: os.tmpdir() });
  assert.equal(
    mixedMergeResult.status,
    0,
    mixedMergeResult.stderr,
  );
  const mixedMergedBytes = await fs.readFile(mixedMergedPath);
  const mixedMerged = JSON.parse(mixedMergedBytes.toString("utf8"));
  assert.deepEqual(
    mixedMerged.segments.map((segment) => [
      segment.startMs,
      segment.endMs,
      segment.text,
    ]),
    [
      [1_250, 1_500, "第二物理片"],
      [3_100, 3_900, "负脉冲片"],
      [4_000, 5_000, "音调片"],
      [6_000, 6_001, "尾帧"],
    ],
  );

  const reviewServer = createTranscriptReviewServer({ webRoot });
  await new Promise((resolve, reject) => {
    reviewServer.once("error", reject);
    reviewServer.listen(0, "127.0.0.1", resolve);
  });
  try {
    const baseUrl = `http://127.0.0.1:${reviewServer.address().port}`;
    const prepareResponse = await fetch(`${baseUrl}/api/prepare`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: mixedMergedBytes,
    });
    assert.equal(prepareResponse.status, 200);
    const preparedReview = await prepareResponse.json();
    preparedReview.template.corrections[0].correctedText =
      "第二物理片已校对";
    const exportResponse = await fetch(`${baseUrl}/api/export`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        sourceBase64: mixedMergedBytes.toString("base64"),
        corrections: preparedReview.template,
        format: "srt",
      }),
    });
    assert.equal(exportResponse.status, 200);
    const exported = await exportResponse.json();
    assert.match(
      exported.exportedText,
      /00:00:01,250 --> 00:00:01,500\n第二物理片已校对(?:\n|$)/u,
    );
    assert.match(
      exported.exportedText,
      /00:00:06,000 --> 00:00:06,001\n尾帧(?:\n|$)/u,
    );
  } finally {
    await new Promise((resolve) => reviewServer.close(resolve));
  }

  assert.deepEqual(await fs.readFile(mixedPath), sourceBytes);
});

test("all-zero chunk input has no merge manifest", async () => {
  const silentPath = path.join(fixtureRoot, "all-digital-silence.wav");
  await writePcm16MonoWav(
    silentPath,
    new Int16Array(2 * NORMALIZED_SAMPLE_RATE + 1),
  );
  const output = path.join(fixtureRoot, "all-silence-skipped");
  const result = runNode([
    prepareCli,
    "--source", silentPath,
    "--stream-index", "0",
    "--output-dir", output,
    "--chunk-seconds", "1",
    "--skip-digital-silence",
  ]);
  assert.equal(result.status, 0, result.stderr);
  const summary = parseCliJson(result);
  assert.equal(summary.status, "no-transcribable-audio");
  assert.equal(summary.chunkCount, 3);
  assert.equal(summary.transcribableChunkCount, 0);
  assert.equal(summary.skippedChunkCount, 3);
  assert.equal(summary.mergeInput, null);
  assert.equal(summary.chunksDirectory, path.join(output, "chunks"));
  assert.equal(summary.whisperOutputsDirectory, null);
  assert.equal(
    await fs.stat(path.join(output, "merge-input.json"))
      .then(() => true, () => false),
    false,
  );
  assert.equal(
    await fs.stat(path.join(output, "chunks"))
      .then(() => true, () => false),
    true,
  );
  assert.equal(
    await fs.stat(path.join(output, "whisper"))
      .then(() => true, () => false),
    false,
  );
  const prepared = JSON.parse(await fs.readFile(
    path.join(output, "PREPARED.json"),
    "utf8",
  ));
  assert.equal(prepared.mergeInputPath, null);
  assert.equal(prepared.whisperOutputsDirectory, null);
  assert.equal(prepared.chunks.length, 3);
  assert.equal(
    prepared.chunks.every((chunk) => chunk.includedInMergeInput === false),
    true,
  );
  assert.equal(
    prepared.chunks.every((chunk) =>
      chunk.diskChunk.persisted === true
      && chunk.reconstructedWav.persisted === false
      && chunk.reconstructedWav.sha256 === chunk.diskChunk.sha256),
    true,
  );
});
