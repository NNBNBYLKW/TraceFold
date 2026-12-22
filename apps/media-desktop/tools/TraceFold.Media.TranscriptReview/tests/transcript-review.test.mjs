import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { after, before, test } from "node:test";
import { fileURLToPath, pathToFileURL } from "node:url";
import { createTranscriptReviewServer } from "../TranscriptReviewServer.mjs";
import { serializeTranscriptDocument } from "../../TraceFold.Media.TranscriptExport/TranscriptProofread.mjs";
import { normalizeWhisperTranscript } from "../WhisperTranscriptImport.mjs";
import {
  buildPlaybackSegmentIndex,
  captureExportSnapshot,
  cancelDeferredAudioSeek,
  createGenerationGate,
  findKeywordMatches,
  hashFileSha256,
  locatePlaybackSegment,
  playbackSegmentIsEmpty,
  playbackSegmentText,
  safeDownloadStem,
  selectKeywordMatch,
  seekAudioToSegment,
} from "../web/review-core.js";

const here = path.dirname(fileURLToPath(import.meta.url));
const fixtureDirectory = process.argv[2];
if (!fixtureDirectory || !path.isAbsolute(fixtureDirectory)) {
  console.error(
    "Usage: node --experimental-vm-modules transcript-review.test.mjs <absolute-new-fixture-directory>",
  );
  process.exit(2);
}
await fs.mkdir(fixtureDirectory, { recursive: false });
const sourcePath = path.join(fixtureDirectory, "segments.json");
const sourceDocument = {
  schemaVersion: 1,
  segments: [
    { startMs: 0, endMs: 2800, text: "第一段：合成音频开场。" },
    { startMs: 3000, endMs: 5900, text: "第二段：这里需要人工校对。" },
  ],
};
await fs.writeFile(sourcePath, `${JSON.stringify(sourceDocument, null, 2)}\n`, "utf8");
const sourceBytes = await fs.readFile(sourcePath);
const sourceHash = createHash("sha256").update(sourceBytes).digest("hex");
const whisperOjDocument = {
  systeminfo: "must-not-enter-review",
  params: {
    translate: false,
    model: "C:\\private\\model.bin",
  },
  transcription: [
    {
      offsets: {from: 250, to: 1750},
      timestamps: {from: "00:00:00,250", to: "00:00:01,750"},
      text: "中文\t<&",
      tokens: [{text: "must-not-enter-review"}],
    },
    {
      offsets: {from: 2000, to: 2600},
      text: "",
    },
  ],
};
const whisperOjPath = path.join(fixtureDirectory, "whisper-oj.json");
await fs.writeFile(
  whisperOjPath,
  `${JSON.stringify(whisperOjDocument, null, 2)}\n`,
  "utf8",
);
const whisperOjBytes = await fs.readFile(whisperOjPath);
const whisperOjRawHash = createHash("sha256")
  .update(whisperOjBytes)
  .digest("hex");
const expectedWhisperNormalizedBytes = Buffer.from(
  serializeTranscriptDocument(
    normalizeWhisperTranscript(whisperOjDocument, whisperOjRawHash),
  ),
  "utf8",
);
const expectedWhisperNormalizedHash = createHash("sha256")
  .update(expectedWhisperNormalizedBytes)
  .digest("hex");
const whisperOjfDocument = structuredClone(whisperOjDocument);
whisperOjfDocument.params.model = "D:\\another-private-model.bin";
whisperOjfDocument.transcription[0].tokens = [
  {id: 1, text: "private-token", offsets: {from: 0, to: 2}},
];
const whisperOjfPath = path.join(fixtureDirectory, "whisper-ojf.json");
await fs.writeFile(
  whisperOjfPath,
  `${JSON.stringify(whisperOjfDocument, null, 2)}\n`,
  "utf8",
);
const whisperOjfBytes = await fs.readFile(whisperOjfPath);

function deterministicRandom(seed) {
  let state = seed >>> 0;
  return () => {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return state / 0x100000000;
  };
}

function legacyLocatePlaybackSegment(index, currentTimeMs) {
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
  for (let ordinal = latestStart; ordinal >= 0; ordinal -= 1) {
    if (index.prefixMaxEnds[ordinal] <= currentTimeMs) break;
    const segment = index.segments[ordinal];
    if (segment.startMs <= currentTimeMs && currentTimeMs < segment.endMs) {
      return segment;
    }
  }
  return null;
}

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
  await new Promise((resolve) => server.close(resolve));
});

test("local static app exposes explicit file inputs and audio controls", async () => {
  const response = await fetch(`${baseUrl}/`);
  assert.equal(response.status, 200);
  assert.match(response.headers.get("content-security-policy"), /media-src blob:/);
  const html = await response.text();
  assert.match(html, /id="audio-file" type="file"/);
  assert.match(html, /id="segments-file" type="file"/);
  assert.match(html, /id="segments-selection-state"[^>]*aria-live="polite"/);
  assert.match(html, /id="segments-file" type="file"[^>]*hidden/);
  assert.match(html, /id="segments-pick" type="button"/);
  assert.match(html, /id="resume-file" type="file"/);
  assert.match(html, /id="resume-file" type="file"[^>]*hidden/);
  assert.match(html, /id="resume-pick" type="button"/);
  assert.match(html, /id="resume-file-status"[^>]*aria-live="polite"/);
  assert.match(html, /<audio id="player" controls/);
  assert.match(html, /id="audio-state"[^>]*role="status"[^>]*aria-live="polite"/);
  assert.match(html, /id="segment-preview-state"[^>]*aria-live="polite"/);
  assert.match(html, /仅试听本段/);
  assert.doesNotMatch(html, /autoplay/);
});

test("prepare and export reuse transcript validation, proofreading and formatting", async () => {
  const prepareResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: sourceBytes,
  });
  assert.equal(prepareResponse.status, 200);
  const prepared = await prepareResponse.json();
  assert.equal(prepared.sourceSha256, sourceHash);
  assert.equal(prepared.template.corrections.length, 2);
  assert.equal(prepared.template.corrections[1].expectedStartMs, 3000);

  prepared.template.corrections[1].correctedText = "第二段：已经人工校对。";
  const exportResponse = await fetch(`${baseUrl}/api/export`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: sourceBytes.toString("base64"),
      corrections: prepared.template,
      format: "vtt",
    }),
  });
  assert.equal(exportResponse.status, 200);
  const exported = await exportResponse.json();
  assert.equal(exported.sourceSha256, sourceHash);
  assert.equal(exported.correctionsApplied, 1);
  assert.match(exported.exportedText, /^WEBVTT\n\n/);
  assert.match(exported.exportedText, /第二段：已经人工校对/);
  assert.equal(
    createHash("sha256").update(await fs.readFile(sourcePath)).digest("hex"),
    sourceHash,
  );
});

test("merged audio binding is strictly projected and malformed declarations fail", async () => {
  const audioBinding = {
    lengthBytes: 3,
    sha256: "A".repeat(64),
    durationMs: 2_000,
    durationEvidence: "operator-declared",
  };
  const mergedDocument = {
    schemaVersion: 1,
    segments: [
      {startMs: 0, endMs: 1_000, text: "merged"},
    ],
    import: {
      kind: "whisper.cpp-segment-timeline/v1",
      audio: {
        ...audioBinding,
        privatePath: "C:\\private\\audio.wav",
      },
      chunks: [{
        privatePath: "C:\\private\\chunk.json",
      }],
    },
  };
  const mergedBytes = Buffer.from(
    `${JSON.stringify(mergedDocument)}\n`,
    "utf8",
  );
  const mergedResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: mergedBytes,
  });
  assert.equal(mergedResponse.status, 200);
  const merged = await mergedResponse.json();
  assert.deepEqual(merged.audioBinding, {
    lengthBytes: 3,
    sha256: "a".repeat(64),
    durationMs: 2_000,
    durationEvidence: "operator-declared",
  });
  assert.doesNotMatch(
    JSON.stringify(merged.audioBinding),
    /private|chunk|C:/u,
  );
  merged.template.corrections[0].correctedText = "merged corrected";
  const mergedExportResponse = await fetch(`${baseUrl}/api/export`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: mergedBytes.toString("base64"),
      corrections: merged.template,
      format: "srt",
    }),
  });
  assert.equal(mergedExportResponse.status, 200);
  const mergedExport = await mergedExportResponse.json();
  const mergedResumeResponse = await fetch(`${baseUrl}/api/resume`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: mergedBytes.toString("base64"),
      correctionBase64: Buffer.from(
        mergedExport.correctedJson,
      ).toString("base64"),
    }),
  });
  assert.equal(mergedResumeResponse.status, 200);
  const mergedResume = await mergedResumeResponse.json();
  assert.deepEqual(mergedResume.audioBinding, merged.audioBinding);

  for (const mutate of [
    (value) => { value.import.audio.lengthBytes = 0; },
    (value) => { value.import.audio.sha256 = "not-a-sha"; },
    (value) => { value.import.audio.durationMs = 0; },
    (value) => { value.import.audio.durationEvidence = "guessed"; },
    (value) => { delete value.import.audio; },
  ]) {
    const invalid = structuredClone(mergedDocument);
    mutate(invalid);
    const invalidResponse = await fetch(`${baseUrl}/api/prepare`, {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify(invalid),
    });
    assert.equal(invalidResponse.status, 400);
    assert.equal(
      (await invalidResponse.json()).code,
      "merged_audio_binding_invalid",
    );
  }

  const unbound = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: sourceBytes,
  }).then((result) => result.json());
  assert.equal(unbound.audioBinding, null);
});

test("browser SHA-256 hashes local files incrementally and supports cancellation", async () => {
  class SliceFile {
    constructor(bytes) {
      this.bytes = Uint8Array.from(bytes);
      this.size = bytes.length;
      this.sliceSizes = [];
      this.wholeReads = 0;
    }
    async arrayBuffer() {
      this.wholeReads += 1;
      return this.bytes.slice().buffer;
    }
    slice(start, end) {
      this.sliceSizes.push(end - start);
      return {
        arrayBuffer: async () => this.bytes.slice(start, end).buffer,
      };
    }
  }

  const ascii = new SliceFile(new TextEncoder().encode("abc"));
  assert.equal(
    await hashFileSha256(ascii, {chunkBytes: 1}),
    "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
  );
  assert.equal(ascii.wholeReads, 0);
  assert.deepEqual(ascii.sliceSizes, [1, 1, 1]);

  const bytes = Buffer.alloc(2 * 1024 * 1024 + 37);
  for (let index = 0; index < bytes.length; index += 1) {
    bytes[index] = (index * 17 + 31) & 0xff;
  }
  const large = new SliceFile(bytes);
  const digest = await hashFileSha256(large, {chunkBytes: 4_096});
  assert.equal(
    digest,
    createHash("sha256").update(bytes).digest("hex"),
  );
  assert.equal(large.wholeReads, 0);
  assert.ok(large.sliceSizes.length > 1);
  assert.ok(large.sliceSizes.every((size) => size <= 4_096));

  const controller = new AbortController();
  let sliceCalls = 0;
  const cancelled = {
    size: 8,
    slice(start, end) {
      sliceCalls += 1;
      return {
        arrayBuffer: async () => {
          controller.abort();
          return new Uint8Array(end - start).buffer;
        },
      };
    },
  };
  await assert.rejects(
    hashFileSha256(cancelled, {
      chunkBytes: 4,
      signal: controller.signal,
    }),
    {
      name: "AbortError",
      code: "audio_identity_verification_cancelled",
    },
  );
  assert.equal(sliceCalls, 1);
});

test("downloaded correction JSON resumes on the same source and rejects forged identity", async () => {
  const prepareResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: sourceBytes,
  });
  const prepared = await prepareResponse.json();
  prepared.template.corrections[0].correctedText = "第一段：续校文本";
  const exportResponse = await fetch(`${baseUrl}/api/export`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: sourceBytes.toString("base64"),
      corrections: prepared.template,
      format: "txt",
    }),
  });
  const exported = await exportResponse.json();

  async function resume(source, correctionJson) {
    return fetch(`${baseUrl}/api/resume`, {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({
        sourceBase64: Buffer.from(source).toString("base64"),
        correctionBase64: Buffer.from(correctionJson).toString("base64"),
      }),
    });
  }

  const resumedResponse = await resume(sourceBytes, exported.correctedJson);
  assert.equal(resumedResponse.status, 200);
  const resumed = await resumedResponse.json();
  assert.equal(resumed.sourceSha256, sourceHash);
  assert.equal(resumed.correctionsApplied, 1);
  assert.equal(
    resumed.template.corrections[0].correctedText,
    "第一段：续校文本",
  );
  assert.equal(
    resumed.template.corrections[0].expectedStartMs,
    prepared.template.corrections[0].expectedStartMs,
  );
  assert.equal(
    resumed.template.corrections[1].correctedText,
    prepared.template.corrections[1].correctedText,
  );

  const wrongSource = JSON.parse(exported.correctedJson);
  wrongSource.proofreading.sourceSha256 = "0".repeat(64);
  const wrongSourceResponse = await resume(
    sourceBytes,
    JSON.stringify(wrongSource),
  );
  assert.equal(wrongSourceResponse.status, 400);
  assert.equal(
    (await wrongSourceResponse.json()).code,
    "resume_source_mismatch",
  );

  const wrongCount = JSON.parse(exported.correctedJson);
  wrongCount.segments.pop();
  wrongCount.proofreading.correctionsApplied = 0;
  const wrongCountResponse = await resume(
    sourceBytes,
    JSON.stringify(wrongCount),
  );
  assert.equal(wrongCountResponse.status, 400);
  assert.equal(
    (await wrongCountResponse.json()).code,
    "resume_segment_count_mismatch",
  );

  const wrongTiming = JSON.parse(exported.correctedJson);
  wrongTiming.segments[1].startMs += 1;
  const wrongTimingResponse = await resume(
    sourceBytes,
    JSON.stringify(wrongTiming),
  );
  assert.equal(wrongTimingResponse.status, 400);
  assert.equal(
    (await wrongTimingResponse.json()).code,
    "resume_segment_timing_mismatch",
  );

  const forgedCount = JSON.parse(exported.correctedJson);
  forgedCount.proofreading.correctionsApplied = 2;
  const forgedCountResponse = await resume(
    sourceBytes,
    JSON.stringify(forgedCount),
  );
  assert.equal(forgedCountResponse.status, 400);
  assert.equal(
    (await forgedCountResponse.json()).code,
    "resume_revision_count_mismatch",
  );
});

test("whisper -oj imports milliseconds and keeps raw and normalized identities separate", async () => {
  const prepareResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: whisperOjBytes,
  });
  assert.equal(prepareResponse.status, 200);
  const prepared = await prepareResponse.json();
  assert.equal(prepared.sourceKind, "whisper.cpp-json");
  assert.equal(prepared.rawSourceSha256, whisperOjRawHash);
  assert.equal(
    prepared.normalizedSegmentJsonSha256,
    expectedWhisperNormalizedHash,
  );
  assert.equal(prepared.sourceSha256, expectedWhisperNormalizedHash);
  assert.notEqual(prepared.rawSourceSha256, prepared.sourceSha256);
  assert.equal(prepared.translationStatus, "source-language");
  assert.equal(prepared.template.corrections.length, 2);
  assert.equal(prepared.template.corrections[0].expectedStartMs, 250);
  assert.equal(prepared.template.corrections[0].expectedEndMs, 1750);
  assert.equal(prepared.template.corrections[1].expectedText, "");
  const serializedTemplate = JSON.stringify(prepared.template);
  assert.doesNotMatch(serializedTemplate, /systeminfo|private\\\\model|tokens/u);

  prepared.template.corrections[0].correctedText = "中文：校对";
  const exportResponse = await fetch(`${baseUrl}/api/export`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: whisperOjBytes.toString("base64"),
      corrections: prepared.template,
      format: "srt",
    }),
  });
  assert.equal(exportResponse.status, 200);
  const exported = await exportResponse.json();
  assert.equal(exported.sourceKind, "whisper.cpp-json");
  assert.equal(exported.rawSourceSha256, whisperOjRawHash);
  assert.equal(
    exported.normalizedSegmentJsonSha256,
    expectedWhisperNormalizedHash,
  );
  assert.equal(exported.sourceSha256, expectedWhisperNormalizedHash);
  assert.equal(exported.correctionsApplied, 1);
  assert.match(exported.exportedText, /中文：校对/);

  const corrected = JSON.parse(exported.correctedJson);
  assert.equal(corrected.schemaVersion, 1);
  assert.equal(corrected.segments.length, 2);
  assert.equal(corrected.segments[1].text, "");
  assert.equal(corrected.import.kind, "whisper.cpp-json/v1");
  assert.equal(corrected.import.rawSourceSha256, whisperOjRawHash);
  assert.equal(corrected.import.textLanguage, "source");
  assert.doesNotMatch(
    exported.correctedJson,
    /systeminfo|private\\\\model|tokens|timestamps/u,
  );
  const resumedResponse = await fetch(`${baseUrl}/api/resume`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: whisperOjBytes.toString("base64"),
      correctionBase64: Buffer.from(exported.correctedJson)
        .toString("base64"),
    }),
  });
  assert.equal(resumedResponse.status, 200);
  const resumed = await resumedResponse.json();
  assert.equal(resumed.sourceKind, "whisper.cpp-json");
  assert.equal(resumed.rawSourceSha256, whisperOjRawHash);
  assert.equal(resumed.sourceSha256, expectedWhisperNormalizedHash);
  assert.equal(resumed.correctionsApplied, 1);
  assert.equal(
    resumed.template.corrections[0].correctedText,
    "中文：校对",
  );
  assert.equal(resumed.template.corrections[1].correctedText, "");
  await fs.writeFile(
    path.join(fixtureDirectory, "whisper-oj.corrected.json"),
    exported.correctedJson,
    "utf8",
  );
  await fs.writeFile(
    path.join(fixtureDirectory, "whisper-oj.corrected.srt"),
    exported.exportedText,
    "utf8",
  );
});

test("whisper -ojf projects only segment facts and rejects translated output", async () => {
  const response = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: whisperOjfBytes,
  });
  assert.equal(response.status, 200);
  const prepared = await response.json();
  assert.equal(prepared.sourceKind, "whisper.cpp-json");
  assert.equal(prepared.rawSourceSha256, createHash("sha256")
    .update(whisperOjfBytes)
    .digest("hex"));
  assert.deepEqual(
    prepared.template.corrections.map((correction) => [
      correction.expectedStartMs,
      correction.expectedEndMs,
      correction.expectedText,
    ]),
    [
      [250, 1750, "中文\t<&"],
      [2000, 2600, ""],
    ],
  );
  assert.doesNotMatch(
    JSON.stringify(prepared),
    /another-private-model|private-token/u,
  );

  const translated = structuredClone(whisperOjDocument);
  translated.params.translate = true;
  const translatedResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: Buffer.from(JSON.stringify(translated)),
  });
  assert.equal(translatedResponse.status, 400);
  assert.equal(
    (await translatedResponse.json()).code,
    "whisper_translation_unsupported",
  );
});

test("whisper zero segments and malformed segment contracts are distinct", async () => {
  const emptyResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: Buffer.from(JSON.stringify({
      systeminfo: "ignored",
      params: {translate: false, model: "ignored"},
      transcription: [],
    })),
  });
  assert.equal(emptyResponse.status, 200);
  const empty = await emptyResponse.json();
  assert.equal(empty.template.corrections.length, 0);
  assert.equal(empty.translationStatus, "source-language");

  const invalidDocuments = [
    {
      expectedCode: "whisper_translation_status_invalid",
      document: {transcription: []},
    },
    {
      expectedCode: "invalid_time_range",
      document: {
        params: {translate: false},
        transcription: [{offsets: {from: 100, to: 100}, text: "zero"}],
      },
    },
    {
      expectedCode: "invalid_time_range",
      document: {
        params: {translate: false},
        transcription: [{offsets: {from: -1, to: 100}, text: "negative"}],
      },
    },
    {
      expectedCode: "segments_out_of_order",
      document: {
        params: {translate: false},
        transcription: [
          {offsets: {from: 2000, to: 3000}, text: "late"},
          {offsets: {from: 1000, to: 1500}, text: "early"},
        ],
      },
    },
    {
      expectedCode: "whisper_segment_invalid",
      document: {
        params: {translate: false},
        transcription: [{offsets: {from: 1.5, to: 2000}, text: "fraction"}],
      },
    },
    {
      expectedCode: "whisper_segment_invalid",
      document: {
        params: {translate: false},
        transcription: [{text: "missing offsets"}],
      },
    },
  ];
  for (const {expectedCode, document} of invalidDocuments) {
    const invalid = await fetch(`${baseUrl}/api/prepare`, {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: Buffer.from(JSON.stringify(document)),
    });
    assert.equal(invalid.status, 400, expectedCode);
    assert.equal((await invalid.json()).code, expectedCode);
  }
});

test("segment click seeks without starting or pausing playback", () => {
  let currentTime = 0;
  let playCalls = 0;
  let pauseCalls = 0;
  const audio = {
    readyState: 1,
    get currentTime() {
      return currentTime;
    },
    set currentTime(value) {
      currentTime = value;
    },
    play() {
      playCalls += 1;
    },
    pause() {
      pauseCalls += 1;
    },
  };
  const result = seekAudioToSegment(audio, 3000);
  assert.equal(result.seconds, 3);
  assert.equal(currentTime, 3);
  assert.equal(playCalls, 0);
  assert.equal(pauseCalls, 0);
});

test("playback segment index handles gaps, empty text and overlapping boundaries", () => {
  const index = buildPlaybackSegmentIndex([
    {segmentIndex: 0, expectedStartMs: 0, expectedEndMs: 1000, correctedText: "first"},
    {segmentIndex: 1, expectedStartMs: 1000, expectedEndMs: 2000, correctedText: ""},
    {segmentIndex: 2, expectedStartMs: 3000, expectedEndMs: 5000, correctedText: "long"},
    {segmentIndex: 3, expectedStartMs: 4000, expectedEndMs: 6000, correctedText: "latest"},
  ]);
  assert.equal(locatePlaybackSegment(index, 999).segmentIndex, 0);
  assert.equal(locatePlaybackSegment(index, 1000).segmentIndex, 1);
  assert.equal(playbackSegmentText(locatePlaybackSegment(index, 1200)), "无可显示文字");
  assert.equal(playbackSegmentIsEmpty(locatePlaybackSegment(index, 1200)), true);
  assert.equal(locatePlaybackSegment(index, 2500), null);
  assert.equal(locatePlaybackSegment(index, 3999).segmentIndex, 2);
  assert.equal(locatePlaybackSegment(index, 4000).segmentIndex, 3);
  assert.equal(locatePlaybackSegment(index, 5999).segmentIndex, 3);
  assert.equal(locatePlaybackSegment(index, 6000), null);

  const literalPlaceholder = buildPlaybackSegmentIndex([
    {segmentIndex: 0, expectedStartMs: 0, expectedEndMs: 1000, correctedText: "无可显示文字"},
  ]);
  const placeholderSegment = locatePlaybackSegment(literalPlaceholder, 500);
  assert.equal(playbackSegmentIsEmpty(placeholderSegment), false);
  assert.equal(playbackSegmentText(placeholderSegment), "无可显示文字");
});

test("indexed playback lookup matches legacy boundaries, ties and overlap priority", () => {
  const corrections = [
    {segmentIndex: 0, expectedStartMs: 0, expectedEndMs: 9000, correctedText: "long"},
    {segmentIndex: 1, expectedStartMs: 1000, expectedEndMs: 2000, correctedText: "short"},
    {segmentIndex: 2, expectedStartMs: 2000, expectedEndMs: 4000, correctedText: "same-start-a"},
    {segmentIndex: 3, expectedStartMs: 2000, expectedEndMs: 4500, correctedText: "same-start-b"},
    {segmentIndex: 4, expectedStartMs: 4000, expectedEndMs: 6000, correctedText: "latest"},
    {segmentIndex: 5, expectedStartMs: 4000, expectedEndMs: 6000, correctedText: "latest-tie"},
    {segmentIndex: 6, expectedStartMs: 7000, expectedEndMs: 7001, correctedText: "dot"},
  ];
  const index = buildPlaybackSegmentIndex(corrections);
  const probes = [-1, 0, 999, 1000, 1999.999, 2000, 3999.999, 4000,
    4499.999, 4500, 5999.999, 6000, 7000.5, 7001, 8999.999, 9000,
    Number.NaN, Number.POSITIVE_INFINITY];
  for (const currentTimeMs of probes) {
    assert.equal(
      locatePlaybackSegment(index, currentTimeMs)?.segmentIndex,
      legacyLocatePlaybackSegment(index, currentTimeMs)?.segmentIndex,
      String(currentTimeMs),
    );
  }

  const random = deterministicRandom(0x5eed);
  const many = Array.from({length: 1200}, (_, ordinal) => {
    const startMs = Math.floor(random() * 9000);
    const durationMs = 1 + Math.floor(random() * 2500);
    return {
      segmentIndex: ordinal,
      expectedStartMs: startMs,
      expectedEndMs: startMs + durationMs,
      correctedText: `random-${ordinal}`,
    };
  });
  const randomIndex = buildPlaybackSegmentIndex(many);
  for (let probe = 0; probe < 4000; probe += 1) {
    const currentTimeMs = random() * 12000 - 500;
    assert.equal(
      locatePlaybackSegment(randomIndex, currentTimeMs)?.segmentIndex,
      legacyLocatePlaybackSegment(randomIndex, currentTimeMs)?.segmentIndex,
      `random probe ${probe}`,
    );
  }

  const covering = Array.from({length: 10_000}, (_, ordinal) => ({
    segmentIndex: ordinal + 1,
    expectedStartMs: 1000 + ordinal * 10,
    expectedEndMs: 1010 + ordinal * 10,
    correctedText: `short-${ordinal}`,
  }));
  covering.unshift({
    segmentIndex: 0,
    expectedStartMs: 0,
    expectedEndMs: 2_000_000,
    correctedText: "covering-long",
  });
  const coveringIndex = buildPlaybackSegmentIndex(covering);
  assert.equal(
    locatePlaybackSegment(coveringIndex, 1_500_000)?.segmentIndex,
    legacyLocatePlaybackSegment(coveringIndex, 1_500_000)?.segmentIndex,
  );
});

test("common ended and active starts bypass the overlap tree", () => {
  const index = buildPlaybackSegmentIndex([
    {segmentIndex: 0, expectedStartMs: 0, expectedEndMs: 1000, correctedText: "first"},
    {segmentIndex: 1, expectedStartMs: 2000, expectedEndMs: 3000, correctedText: "second"},
  ]);
  index.maxEndTree.fill(-Infinity);

  assert.equal(locatePlaybackSegment(index, 1500), null);
  assert.equal(locatePlaybackSegment(index, 2500).segmentIndex, 1);
});

test("late A load failure cannot replace newer selected source B", () => {
  const gate = createGenerationGate();
  let displayedSource;
  const settle = (generation, value) => {
    if (gate.isCurrent(generation)) displayedSource = value;
  };

  const a = gate.begin();
  const b = gate.begin();
  settle(a, "stale A");
  settle(b, "current B");
  assert.equal(displayedSource, "current B");

  const cleared = gate.begin();
  gate.begin();
  settle(cleared, "stale cleared result");
  assert.equal(displayedSource, "current B");
});

test("keyword navigation uses corrected text and never auto-plays", () => {
  const corrections = [
    {segmentIndex: 0, expectedStartMs: 0, expectedEndMs: 1000, expectedText: "Alpha", correctedText: "第一段"},
    {segmentIndex: 1, expectedStartMs: 1000, expectedEndMs: 2000, expectedText: "keyword", correctedText: "第二段 Keyword"},
    {segmentIndex: 2, expectedStartMs: 3000, expectedEndMs: 4000, expectedText: "keyword", correctedText: "已经校对"},
    {segmentIndex: 3, expectedStartMs: 4000, expectedEndMs: 5000, expectedText: "none", correctedText: "KEYWORD 尾段"},
  ];
  const matches = findKeywordMatches(corrections, "  keyword ");
  assert.deepEqual(
    matches.map((match) => match.segmentIndex),
    [1, 3],
  );
  assert.equal(selectKeywordMatch(matches, -1, 1), 0);
  assert.equal(selectKeywordMatch(matches, 0, 1), 1);
  assert.equal(selectKeywordMatch(matches, 1, 1), -1);
  assert.equal(selectKeywordMatch(matches, -1, -1), 1);
  assert.equal(selectKeywordMatch(matches, 1, -1), 0);
  assert.equal(selectKeywordMatch(matches, 0, -1), -1);
  assert.deepEqual(findKeywordMatches(corrections, "原文"), []);
  assert.throws(() => findKeywordMatches(corrections, "   "), /required/);
});

test("export keeps click-time source name and content when B replaces A", () => {
  const gate = createGenerationGate();
  const a = gate.begin();
  const template = {
    sourceSha256: "a".repeat(64),
    corrections: [{
      segmentIndex: 0,
      expectedStartMs: 0,
      expectedEndMs: 1000,
      expectedText: "A",
      correctedText: "A corrected",
    }],
  };
  const snapshot = captureExportSnapshot({
    sourceFile: {name: "A-segments.json"},
    sourceBase64: "YQ==",
    template,
    format: "srt",
    generation: a,
  });

  template.corrections[0].correctedText = "mutated after click";
  gate.begin();

  assert.equal(gate.isCurrent(snapshot.generation), false);
  assert.equal(snapshot.sourceName, "A-segments.json");
  assert.equal(snapshot.corrections.corrections[0].correctedText, "A corrected");
  assert.equal(safeDownloadStem(snapshot.sourceName), "A-segments");
});

test("deferred old media callback cannot seek the replacement audio", () => {
  const gate = createGenerationGate();
  let callback;
  let currentTime = 0;
  const audio = {
    readyState: 0,
    get currentTime() {
      return currentTime;
    },
    set currentTime(value) {
      currentTime = value;
    },
    addEventListener(_name, listener) {
      callback = listener;
    },
    removeEventListener(_name, listener) {
      if (callback === listener) callback = undefined;
    },
  };

  const a = gate.begin();
  seekAudioToSegment(audio, 1000, {
    isCurrent: () => gate.isCurrent(a),
  });
  const b = gate.begin();
  seekAudioToSegment(audio, 2000, {
    isCurrent: () => gate.isCurrent(b),
  });
  audio.readyState = 1;

  callback();
  assert.equal(currentTime, 2);
});

test("same audio keeps only the latest deferred segment click", () => {
  let callback;
  let currentTime = 0;
  const audio = {
    readyState: 0,
    get currentTime() {
      return currentTime;
    },
    set currentTime(value) {
      currentTime = value;
    },
    addEventListener(_name, listener) {
      callback = listener;
    },
    removeEventListener(_name, listener) {
      if (callback === listener) callback = undefined;
    },
  };

  const first = seekAudioToSegment(audio, 1000);
  const second = seekAudioToSegment(audio, 3000);
  assert.equal(first.deferred, true);
  assert.equal(second.deferred, true);
  assert.equal(typeof callback, "function");
  audio.readyState = 1;
  callback();
  assert.equal(currentTime, 3);

  let cancelledCallback;
  const replaced = {
    readyState: 0,
    addEventListener(_name, listener) {
      cancelledCallback = listener;
    },
    removeEventListener(_name, listener) {
      if (cancelledCallback === listener) cancelledCallback = undefined;
    },
  };
  seekAudioToSegment(replaced, 2000);
  cancelDeferredAudioSeek(replaced);
  assert.equal(cancelledCallback, undefined);
});

test("review module wires selection, export and media gates into live paths", async () => {
  const response = await fetch(`${baseUrl}/review.js`);
  assert.equal(response.status, 200);
  const script = await response.text();
  assert.match(script, /createGenerationGate/u);
  assert.match(script, /cancelDeferredAudioSeek/u);
  assert.match(
    script,
    /sourceCandidateGeneration\.isCurrent\(generation\)/u,
  );
  assert.match(script, /captureExportSnapshot/u);
  assert.match(script, /sourceGeneration\.isCurrent\(snapshot\.generation\)/u);
  assert.match(
    script,
    /isCurrent:\s*\(\)\s*=>\s*cardIsCurrent\(\)\s*&&\s*audioGeneration\.isCurrent\(generation\)\s*&&\s*audioFile === selectedAudio/u,
  );
  assert.match(script, /buildPlaybackSegmentIndex/u);
  assert.match(script, /findKeywordMatches/u);
  assert.match(script, /selectKeywordMatch/u);
  assert.match(script, /timeupdate/u);
  assert.doesNotMatch(script, /querySelectorAll\(["']textarea/u);
});

test("mismatched source hash and timing injection are rejected", async () => {
  const prepareResponse = await fetch(`${baseUrl}/api/prepare`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: sourceBytes,
  });
  const prepared = await prepareResponse.json();

  const wrongHash = structuredClone(prepared.template);
  wrongHash.sourceSha256 = "0".repeat(64);
  const hashResponse = await fetch(`${baseUrl}/api/export`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: sourceBytes.toString("base64"),
      corrections: wrongHash,
      format: "txt",
    }),
  });
  assert.equal(hashResponse.status, 400);
  assert.equal((await hashResponse.json()).code, "corrections_source_mismatch");

  const injected = structuredClone(prepared.template);
  injected.corrections[1].startMs = 1;
  const injectedResponse = await fetch(`${baseUrl}/api/export`, {
    method: "POST",
    headers: {"Content-Type": "application/json"},
    body: JSON.stringify({
      sourceBase64: sourceBytes.toString("base64"),
      corrections: injected,
      format: "txt",
    }),
  });
  assert.equal(injectedResponse.status, 400);
  assert.equal((await injectedResponse.json()).code, "correction_shape_invalid");
});

test("static route rejects traversal and external paths", async () => {
  const traversal = await fetch(`${baseUrl}/..%2fTranscriptReviewServer.mjs`);
  assert.equal(traversal.status, 404);
  const external = await fetch(`${baseUrl}/https://example.com/`);
  assert.equal(external.status, 404);
});

process.once("exit", (code) => {
  if (code === 0) {
    console.log(JSON.stringify({
      status: "Passed",
      explicitFileInputs: true,
      segmentSeekSeconds: 3,
      autoPlayCalls: 0,
      pauseCalls: 0,
      sourcePreserved: true,
      sameProofreadingAndFormatterPath: true,
      staleSelectionResultsDiscarded: true,
      clickTimeExportIdentity: true,
      staleMediaSeekRejected: true,
      sameAudioLatestSeekOnly: true,
      localLoopbackOnly: true,
      actualBrowserGaze: "NotRun",
      correctedTextKeywordNavigation: true,
      keywordNavigationAutoPlayCommands: 0,
      whisperOjMilliseconds: true,
      whisperOjfWhitelist: true,
      whisperRawAndNormalizedDigestsSeparated: true,
      whisperTranslationRejected: true,
      whisperZeroSegmentsAccepted: true,
      resumeNativeAndWhisper: true,
      resumeSourceAndTimingGuards: true,
      resumeHiddenFileInput: true,
    }));
  }
});
