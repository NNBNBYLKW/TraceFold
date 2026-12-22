import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createTranscriptReviewServer } from "../TranscriptReviewServer.mjs";
import {
  MAX_MERGE_MANIFEST_BYTES,
  MAX_MERGED_SEGMENTS,
  MERGE_MANIFEST_KIND,
  SIMPLE_MERGE_INPUT_KIND,
  mergeWhisperSegmentTimeline,
} from "../WhisperSegmentTimelineMerge.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const fixtureDirectory = process.argv[2];
if (!fixtureDirectory || !path.isAbsolute(fixtureDirectory)) {
  console.error(
    "Usage: node --experimental-vm-modules transcript-merge-timeline.test.mjs <absolute-new-fixture-directory>",
  );
  process.exit(2);
}
await fs.mkdir(fixtureDirectory, { recursive: false });

const mergerPath = path.join(here, "../WhisperSegmentTimelineMerge.mjs");

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function createSyntheticWav(durationSeconds) {
  const sampleRate = 8000;
  const channels = 1;
  const bitsPerSample = 16;
  const sampleCount = sampleRate * durationSeconds;
  const dataSize = sampleCount * channels * (bitsPerSample / 8);
  const bytes = Buffer.alloc(44 + dataSize);
  bytes.write("RIFF", 0, "ascii");
  bytes.writeUInt32LE(36 + dataSize, 4);
  bytes.write("WAVE", 8, "ascii");
  bytes.write("fmt ", 12, "ascii");
  bytes.writeUInt32LE(16, 16);
  bytes.writeUInt16LE(1, 20);
  bytes.writeUInt16LE(channels, 22);
  bytes.writeUInt32LE(sampleRate, 24);
  bytes.writeUInt32LE(sampleRate * channels * (bitsPerSample / 8), 28);
  bytes.writeUInt16LE(channels * (bitsPerSample / 8), 32);
  bytes.writeUInt16LE(bitsPerSample, 34);
  bytes.write("data", 36, "ascii");
  bytes.writeUInt32LE(dataSize, 40);
  for (let index = 0; index < sampleCount; index += 1) {
    const frequency = index < sampleCount / 2 ? 220 : 440;
    const sample = Math.round(
      Math.sin((2 * Math.PI * frequency * index) / sampleRate) * 1200,
    );
    bytes.writeInt16LE(sample, 44 + index * 2);
  }
  return bytes;
}

async function writeJson(filePath, value) {
  const bytes = Buffer.from(`${JSON.stringify(value, null, 2)}\n`, "utf8");
  await fs.writeFile(filePath, bytes);
  return {
    path: filePath,
    bytes,
    sha256: sha256(bytes),
  };
}

function whisperDocument(localSegments) {
  return {
    systeminfo: "must-not-enter-output",
    params: {
      translate: false,
      model: "C:\\private\\model.bin",
    },
    transcription: localSegments.map((segment) => ({
      offsets: {
        from: segment.from,
        to: segment.to,
      },
      timestamps: {
        from: "must-not-enter-output",
        to: "must-not-enter-output",
      },
      text: segment.text,
      tokens: [{text: "must-not-enter-output"}],
    })),
  };
}

function manifestFor(audio, chunks) {
  return {
    schemaVersion: 1,
    kind: MERGE_MANIFEST_KIND,
    mappingSource: "operator-declared",
    orderingPolicy: "sort-by-offset",
    overlapPolicy: "reject",
    gapPolicy: "allow",
    translatePolicy: "reject",
    audio,
    chunks,
  };
}

function chunkFor(file, offsetMs, lengthMs, audio) {
  return {
    path: file.path,
    inputBytes: file.bytes.length,
    inputSha256: file.sha256,
    offsetMs,
    lengthMs,
    sourceAudioLengthBytes: audio.lengthBytes,
    sourceAudioSha256: audio.sha256,
  };
}

function runCli(inputPath, outputPath, mode = "--manifest") {
  return spawnSync(
    process.execPath,
    [mergerPath, mode, inputPath, "--output", outputPath],
    {
      encoding: "utf8",
      env: process.env,
      timeout: 20_000,
      windowsHide: true,
    },
  );
}

function parseCliError(result) {
  const line = result.stderr.trim().split(/\r?\n/u)[0];
  return JSON.parse(line);
}

const audioBytes = createSyntheticWav(30);
const audioPath = path.join(fixtureDirectory, "timeline-source.wav");
await fs.writeFile(audioPath, audioBytes);
const audio = {
  path: audioPath,
  lengthBytes: audioBytes.length,
  sha256: sha256(audioBytes),
  durationMs: 30_000,
  durationEvidence: "operator-declared",
};

const firstPath = path.join(fixtureDirectory, "chunk-first.json");
const first = await writeJson(
  firstPath,
  whisperDocument([
    {from: 500, to: 1_500, text: "第一段：合成音。"},
    {from: 1_600, to: 1_700, text: ""},
  ]),
);
const secondPath = path.join(fixtureDirectory, "chunk-second.json");
const second = await writeJson(
  secondPath,
  whisperDocument([
    {from: 3_000, to: 4_500, text: "第二段：时间线定位标记。"},
  ]),
);

const primaryManifest = manifestFor(audio, [
  chunkFor(second, 21_000, 9_000, audio),
  chunkFor(first, 0, 12_000, audio),
]);
const primaryManifestPath = path.join(fixtureDirectory, "merge-manifest.json");
await writeJson(primaryManifestPath, primaryManifest);
const simpleInputPath = path.join(fixtureDirectory, "simple-input.json");
await writeJson(simpleInputPath, {
  schemaVersion: 1,
  kind: SIMPLE_MERGE_INPUT_KIND,
  audioPath,
  audioDurationMs: 30_000,
  chunks: [
    {
      path: secondPath,
      offsetMs: 21_000,
      lengthMs: 9_000,
    },
    {
      path: firstPath,
      offsetMs: 0,
      lengthMs: 12_000,
    },
  ],
});

let server;
let baseUrl;
before(async () => {
  server = createTranscriptReviewServer({ webRoot: path.join(here, "../web") });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  baseUrl = `http://127.0.0.1:${server.address().port}`;
});
after(async () => {
  if (server) await new Promise((resolve) => server.close(resolve));
});

test("explicit manifest sorts chunks and feeds the real prepare/template and SRT consumer", async () => {
  const mergedPath = path.join(fixtureDirectory, "merged-timeline.json");
  const result = runCli(primaryManifestPath, mergedPath);
  assert.equal(result.status, 0, result.stderr);
  const cli = JSON.parse(result.stdout.trim());
  assert.equal(cli.status, "ok");
  assert.equal(cli.inputKind, "strict-manifest");
  assert.equal(cli.chunks, 2);
  assert.equal(cli.segments, 3);

  const mergedBytes = await fs.readFile(mergedPath);
  assert.equal(sha256(mergedBytes), cli.outputSha256);
  const merged = JSON.parse(mergedBytes.toString("utf8"));
  assert.deepEqual(
    merged.segments.map((segment) => [
      segment.startMs,
      segment.endMs,
      segment.text,
    ]),
    [
      [500, 1_500, "第一段：合成音。"],
      [1_600, 1_700, ""],
      [24_000, 25_500, "第二段：时间线定位标记。"],
    ],
  );
  assert.equal(merged.import.kind, "whisper.cpp-segment-timeline/v1");
  assert.equal(merged.import.mappingSource, "operator-declared");
  assert.equal(merged.import.mergeInput.kind, "strict-manifest");
  assert.equal(merged.import.audio.sha256, audio.sha256);
  assert.equal(merged.import.audio.durationEvidence, "operator-declared");
  assert.deepEqual(
    merged.import.chunks.map((chunk) => [
      chunk.offsetMs,
      chunk.lengthMs,
      chunk.segmentCount,
    ]),
    [
      [0, 12_000, 2],
      [21_000, 9_000, 1],
    ],
  );
  assert.doesNotMatch(
    JSON.stringify(merged),
    /systeminfo|private|must-not-enter-output|timeline-source\.wav|chunk-first\.json|chunk-second\.json/u,
  );
  assert.equal(
    sha256(await fs.readFile(firstPath)),
    first.sha256,
  );
  assert.equal(
    sha256(await fs.readFile(secondPath)),
    second.sha256,
  );
  assert.equal(
    sha256(await fs.readFile(audioPath)),
    audio.sha256,
  );

  const prepareResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: mergedBytes,
  });
  assert.equal(prepareResponse.status, 200);
  const prepared = await prepareResponse.json();
  assert.equal(prepared.sourceKind, "segments-v1");
  assert.equal(prepared.sourceSha256, cli.outputSha256);
  assert.deepEqual(prepared.audioBinding, merged.import.audio);
  assert.deepEqual(
    prepared.template.corrections.map((correction) => [
      correction.expectedStartMs,
      correction.expectedEndMs,
      correction.expectedText,
    ]),
    [
      [500, 1_500, "第一段：合成音。"],
      [1_600, 1_700, ""],
      [24_000, 25_500, "第二段：时间线定位标记。"],
    ],
  );
  prepared.template.corrections[2].correctedText =
    "第二段：经现有校对路径确认。";

  const exportResponse = await fetch(`${baseUrl}/api/export`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: mergedBytes.toString("base64"),
      corrections: prepared.template,
      format: "srt",
    }),
  });
  assert.equal(exportResponse.status, 200);
  const exported = await exportResponse.json();
  assert.equal(exported.sourceSha256, cli.outputSha256);
  assert.match(
    exported.exportedText,
    /00:00:24,000 --> 00:00:25,500\n第二段：经现有校对路径确认。/u,
  );
});

test("simple mode accepts only paths, duration, offsets and lengths, then computes pins locally", async () => {
  const mergedPath = path.join(fixtureDirectory, "simple-merged.json");
  const result = runCli(
    simpleInputPath,
    mergedPath,
    "--simple-manifest",
  );
  assert.equal(result.status, 0, result.stderr);
  const cli = JSON.parse(result.stdout.trim());
  assert.equal(cli.inputKind, "simple-manifest");
  const merged = JSON.parse(await fs.readFile(mergedPath, "utf8"));
  assert.equal(merged.import.mergeInput.kind, "simple-manifest");
  assert.equal(merged.import.audio.lengthBytes, audioBytes.length);
  assert.equal(merged.import.audio.sha256, audio.sha256);
  assert.deepEqual(
    merged.import.chunks.map((chunk) => [
      chunk.inputBytes,
      chunk.inputSha256,
      chunk.offsetMs,
    ]),
    [
      [first.bytes.length, first.sha256, 0],
      [second.bytes.length, second.sha256, 21_000],
    ],
  );
  assert.deepEqual(
    merged.segments.map((segment) => segment.startMs),
    [500, 1_600, 24_000],
  );
});

test("identical zero-result bytes from different paths stay valid in both modes", async () => {
  const emptyDocument = whisperDocument([]);
  const emptyPath = path.join(fixtureDirectory, "chunk-empty-a.json");
  const empty = await writeJson(emptyPath, emptyDocument);
  const secondEmptyPath = path.join(
    fixtureDirectory,
    "chunk-empty-b.json",
  );
  const secondEmpty = await writeJson(secondEmptyPath, emptyDocument);
  assert.notEqual(empty.path, secondEmpty.path);
  assert.equal(empty.sha256, secondEmpty.sha256);

  const voicedPath = path.join(fixtureDirectory, "chunk-voiced-after-empty.json");
  const voiced = await writeJson(
    voicedPath,
    whisperDocument([{from: 100, to: 700, text: "后一条有声。"}]),
  );
  const emptyTextPath = path.join(fixtureDirectory, "chunk-empty-text.json");
  const emptyText = await writeJson(
    emptyTextPath,
    whisperDocument([{from: 1_000, to: 1_500, text: ""}]),
  );

  const strictManifestPath = path.join(
    fixtureDirectory,
    "duplicate-empty-manifest.json",
  );
  await writeJson(
    strictManifestPath,
    manifestFor(audio, [
      chunkFor(emptyText, 8_000, 2_000, audio),
      chunkFor(voiced, 5_000, 2_000, audio),
      chunkFor(secondEmpty, 2_000, 1_000, audio),
      chunkFor(empty, 1_000, 1_000, audio),
    ]),
  );
  const strictOutput = path.join(
    fixtureDirectory,
    "duplicate-empty-strict-merged.json",
  );
  const strictResult = runCli(strictManifestPath, strictOutput);
  assert.equal(strictResult.status, 0, strictResult.stderr);

  const simplePath = path.join(
    fixtureDirectory,
    "duplicate-empty-simple.json",
  );
  await writeJson(simplePath, {
    schemaVersion: 1,
    kind: SIMPLE_MERGE_INPUT_KIND,
    audioPath,
    audioDurationMs: 30_000,
    chunks: [
      {path: emptyPath, offsetMs: 1_000, lengthMs: 1_000},
      {path: voicedPath, offsetMs: 5_000, lengthMs: 2_000},
      {path: secondEmptyPath, offsetMs: 2_000, lengthMs: 1_000},
      {path: emptyTextPath, offsetMs: 8_000, lengthMs: 2_000},
    ],
  });
  const simpleOutput = path.join(
    fixtureDirectory,
    "duplicate-empty-simple-merged.json",
  );
  const simpleResult = runCli(
    simplePath,
    simpleOutput,
    "--simple-manifest",
  );
  assert.equal(simpleResult.status, 0, simpleResult.stderr);

  const strictDocument = JSON.parse(await fs.readFile(strictOutput, "utf8"));
  const simpleDocument = JSON.parse(await fs.readFile(simpleOutput, "utf8"));
  const expectedSegments = [
    {startMs: 5_100, endMs: 5_700, text: "后一条有声。"},
    {startMs: 9_000, endMs: 9_500, text: ""},
  ];
  assert.deepEqual(strictDocument.segments, expectedSegments);
  assert.deepEqual(simpleDocument.segments, expectedSegments);
  assert.equal(strictDocument.import.chunks[0].segmentCount, 0);
  assert.equal(strictDocument.import.chunks[1].segmentCount, 0);
  assert.equal(strictDocument.import.chunks[2].segmentCount, 1);
  assert.equal(
    strictDocument.import.chunks[0].inputSha256,
    strictDocument.import.chunks[1].inputSha256,
  );
  assert.equal(simpleDocument.import.mergeInput.kind, "simple-manifest");
  assert.equal(strictDocument.import.mergeInput.kind, "strict-manifest");
});

test("identity, source, overlap, local-boundary and translation failures create no output", async () => {
  const invalidCases = [
    {
      name: "audio-hash",
      expected: "audio_identity_mismatch",
      mutate(manifest) {
        manifest.audio.sha256 = "0".repeat(64);
        for (const chunk of manifest.chunks) {
          chunk.sourceAudioSha256 = manifest.audio.sha256;
        }
      },
    },
    {
      name: "chunk-hash",
      expected: "chunk_input_identity_mismatch",
      mutate(manifest) {
        manifest.chunks[0].inputSha256 = "0".repeat(64);
      },
    },
    {
      name: "different-source",
      expected: "merge_chunk_source_audio_mismatch",
      mutate(manifest) {
        manifest.chunks[0].sourceAudioSha256 = "1".repeat(64);
      },
    },
    {
      name: "overlap",
      expected: "merge_chunk_timeline_overlap",
      mutate(manifest) {
        manifest.chunks[0].offsetMs = 5_000;
        manifest.chunks[0].lengthMs = 9_000;
      },
    },
    {
      name: "too-narrow-local-chunk",
      expected: "chunk_segment_outside_range",
      mutate(manifest) {
        manifest.chunks[0].lengthMs = 1_000;
      },
    },
  ];

  for (const invalid of invalidCases) {
    const manifest = structuredClone(primaryManifest);
    invalid.mutate(manifest);
    const manifestPath = path.join(
      fixtureDirectory,
      `invalid-${invalid.name}-manifest.json`,
    );
    await writeJson(manifestPath, manifest);
    const outputPath = path.join(
      fixtureDirectory,
      `invalid-${invalid.name}-output.json`,
    );
    const result = runCli(manifestPath, outputPath);
    assert.equal(result.status, 2, `${invalid.name}: ${result.stderr}`);
    assert.equal(parseCliError(result).code, invalid.expected);
    await assert.rejects(fs.stat(outputPath), {code: "ENOENT"});
  }

  const translatedPath = path.join(
    fixtureDirectory,
    "chunk-translated.json",
  );
  const translatedDocument = whisperDocument([
    {from: 100, to: 1_100, text: "translated"},
  ]);
  translatedDocument.params.translate = true;
  const translated = await writeJson(translatedPath, translatedDocument);
  const translatedManifestPath = path.join(
    fixtureDirectory,
    "translated-manifest.json",
  );
  await writeJson(
    translatedManifestPath,
    manifestFor(audio, [
      chunkFor(translated, 0, 2_000, audio),
    ]),
  );
  const translatedOutput = path.join(
    fixtureDirectory,
    "translated-output.json",
  );
  const translatedResult = runCli(
    translatedManifestPath,
    translatedOutput,
  );
  assert.equal(translatedResult.status, 2);
  assert.equal(
    parseCliError(translatedResult).code,
    "whisper_translation_unsupported",
  );
  await assert.rejects(fs.stat(translatedOutput), {code: "ENOENT"});
});

test("an existing output is never overwritten", async () => {
  const outputPath = path.join(fixtureDirectory, "existing-output.json");
  const sentinel = Buffer.from("existing-output-must-survive\n", "utf8");
  await fs.writeFile(outputPath, sentinel);
  const result = runCli(primaryManifestPath, outputPath);
  assert.equal(result.status, 2);
  assert.equal(parseCliError(result).code, "output_exists");
  assert.deepEqual(await fs.readFile(outputPath), sentinel);
});

test("library reports missing explicit paths and the CLI help is direct", async () => {
  assert.equal(MAX_MERGE_MANIFEST_BYTES, 1024 * 1024);
  assert.equal(MAX_MERGED_SEGMENTS, 100_000);
  await assert.rejects(
    mergeWhisperSegmentTimeline(path.join(fixtureDirectory, "missing.json")),
    {code: "manifest_unreadable"},
  );
  const help = spawnSync(
    process.execPath,
    [mergerPath, "--help"],
    {encoding: "utf8", windowsHide: true},
  );
  assert.equal(help.status, 0);
  assert.match(help.stdout, /--simple-manifest <absolute-simple\.json>/u);
  assert.match(help.stdout, /--manifest <absolute-strict-manifest\.json>/u);
  assert.match(help.stdout, /cannot prove acoustic provenance/u);
});

test("merged output limits reject before later inputs and permit an exact boundary", async () => {
  const baseline = await mergeWhisperSegmentTimeline(primaryManifestPath);
  const exact = await mergeWhisperSegmentTimeline(
    primaryManifestPath,
    {
      maxOutputBytes: baseline.bytes.length,
      maxSegments: baseline.document.segments.length,
    },
  );
  assert.equal(exact.bytes.length, baseline.bytes.length);
  await assert.rejects(
    mergeWhisperSegmentTimeline(
      primaryManifestPath,
      {
        maxOutputBytes: baseline.bytes.length - 1,
        maxSegments: baseline.document.segments.length,
      },
    ),
    {code: "merged_output_too_large"},
  );

  const earlyManifest = structuredClone(primaryManifest);
  earlyManifest.chunks[0].lengthMs = 5_000;
  earlyManifest.chunks.push({
    path: path.join(fixtureDirectory, "must-not-be-read.json"),
    inputBytes: 123,
    inputSha256: "2".repeat(64),
    offsetMs: 27_000,
    lengthMs: 1_000,
    sourceAudioLengthBytes: audio.lengthBytes,
    sourceAudioSha256: audio.sha256,
  });
  const earlyManifestPath = path.join(
    fixtureDirectory,
    "early-limit-manifest.json",
  );
  await writeJson(earlyManifestPath, earlyManifest);
  await assert.rejects(
    mergeWhisperSegmentTimeline(
      earlyManifestPath,
      {maxSegments: 1},
    ),
    {code: "merged_segment_count_exceeded"},
  );
  await assert.rejects(
    mergeWhisperSegmentTimeline(
      earlyManifestPath,
      {maxOutputBytes: 256, maxSegments: 10},
    ),
    {code: "merged_output_too_large"},
  );
});
