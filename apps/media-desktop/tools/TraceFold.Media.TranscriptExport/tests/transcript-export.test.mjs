import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { spawn, spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import {
  normalizeTranscript,
  normalizeTranscriptText,
  renderTranscript,
  writeExclusive,
} from "../TranscriptExport.mjs";

const directory = path.dirname(fileURLToPath(import.meta.url));
const cli = path.resolve(directory, "../TranscriptExport.mjs");
const fixtureDirectory = process.argv[2];
if (!fixtureDirectory || !path.isAbsolute(fixtureDirectory)) {
  console.error("Usage: node --experimental-vm-modules transcript-export.test.mjs <absolute-fixture-directory>");
  process.exit(2);
}

const validInput = path.join(fixtureDirectory, "segments.json");
const invalidInput = path.join(fixtureDirectory, "invalid-segments.json");
const txtOutput = path.join(fixtureDirectory, "transcript.txt");
const srtOutput = path.join(fixtureDirectory, "transcript.srt");
const vttOutput = path.join(fixtureDirectory, "transcript.vtt");
const invalidOutput = path.join(fixtureDirectory, "invalid.txt");
const preservedOutput = path.join(fixtureDirectory, "preserved.txt");
const concurrentOutput = path.join(fixtureDirectory, "concurrent.txt");

for (const target of [
  txtOutput,
  srtOutput,
  vttOutput,
  invalidOutput,
  preservedOutput,
  concurrentOutput,
]) {
  try {
    await fs.access(target);
    throw new Error(`test output must start absent: ${target}`);
  } catch (error) {
    if (error.code !== "ENOENT") throw error;
  }
}

function sha256(value) {
  return createHash("sha256").update(value).digest("hex");
}

function legacyNormalizeTranscriptText(value) {
  const lines = value
    .replaceAll("\r\n", "\n")
    .replaceAll("\r", "\n")
    .split("\n");
  while (lines.length > 0 && lines[0].trim().length === 0) lines.shift();
  while (lines.length > 0 && lines.at(-1).trim().length === 0) lines.pop();
  return lines.join("\n");
}

const normalizationSamples = [
  "  \t\r\n\r\n正 文\t  \r\n\r\n内部\t空白行保留\r\n  \r\n尾行  \r\n\t\r\n",
  "\t\r\n \r\n\t\r\n",
  "第一行\r第二行\r",
  "İ😀\n  中文\t\n<不转义 TXT>",
  `${"\r\n".repeat(20_000)}长前导空白后的正文\n\n`,
];
for (const sample of normalizationSamples) {
  assert.equal(
    normalizeTranscriptText(sample),
    legacyNormalizeTranscriptText(sample),
  );
}

function legacyNormalizeTranscript(document) {
  const normalized = [];
  for (const segment of document.segments) {
    const text = legacyNormalizeTranscriptText(segment.text);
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

const parityDocument = {
  schemaVersion: 1,
  segments: [
    {
      startMs: 0,
      endMs: 1_250,
      text: "\r\n\t\r\n第一行\t  \r\n\r\n第二行 😀 İ\r\n",
    },
    {
      startMs: 1_250,
      endMs: 2_000,
      text: "\r\n\t \r\n",
    },
    {
      startMs: 3_723_456,
      endMs: 3_725_000,
      text: "跨小时中文\n第二行\n<tag>&",
    },
  ],
};
const parityNew = normalizeTranscript(parityDocument);
const parityLegacy = legacyNormalizeTranscript(parityDocument);
assert.deepEqual(parityNew, parityLegacy);
for (const format of ["txt", "srt", "vtt"]) {
  assert.equal(
    Buffer.from(renderTranscript(parityNew, format)).toString("hex"),
    Buffer.from(renderTranscript(parityLegacy, format)).toString("hex"),
  );
}

const document = JSON.parse(await fs.readFile(validInput, "utf8"));
const normalized = normalizeTranscript(document);
assert.equal(normalized.length, 3, "empty text segment should be skipped");
assert.match(normalized[0].text, /\n/, "multiline text should be preserved");

const txt = renderTranscript(normalized, "txt");
assert.match(txt, /\[00:00:00\.000 --> 00:00:01\.250\]/);
assert.match(txt, /第一句。\n\n第二行。/);
assert.match(txt, /\[01:02:03\.456 --> 01:02:05\.000\]/);
assert.match(txt, /跨小时中文字幕。/);
assert.match(txt, /手工合成分段，不是自动转写。/);
assert.doesNotMatch(txt, /空文本/);

const srt = renderTranscript(normalized, "srt");
assert.match(srt, /^1\n00:00:00,000 --> 00:00:01,250\n/);
assert.match(srt, /\n3\n01:02:03,456 --> 01:02:05,000\n/);
assert.match(srt, /第一句。\n第二行。/);
assert.doesNotMatch(srt, /第一句。\n\n第二行。/);
assert.doesNotMatch(srt, /空文本/);

const vtt = renderTranscript(normalized, "vtt");
assert.match(vtt, /^WEBVTT\n\n00:00:00\.000 --> 00:00:01\.250\n/);
assert.match(vtt, /\n\n01:02:03\.456 --> 01:02:05\.000\n/);
assert.match(vtt, /跨小时中文字幕。/);
assert.match(vtt, /第一句。\n第二行。/);
assert.doesNotMatch(vtt, /第一句。\n\n第二行。/);

const run = (input, format, output) => {
  const args = [cli, "--input", input, "--format", format];
  if (output) args.push("--output", output);
  return spawnSync(process.execPath, args, {
    cwd: path.resolve(directory, "../../../../.."),
    encoding: "utf8",
    timeout: 30_000,
  });
};

for (const [format, output, expected] of [
  ["txt", txtOutput, txt],
  ["srt", srtOutput, srt],
  ["vtt", vttOutput, vtt],
]) {
  const result = run(validInput, format, output);
  assert.equal(result.status, 0, result.stderr);
  assert.equal(await fs.readFile(output, "utf8"), expected);
}

const originalHash = sha256(await fs.readFile(txtOutput));
const overwrite = run(validInput, "txt", txtOutput);
assert.equal(overwrite.status, 2);
assert.match(overwrite.stderr, /output_exists/);
assert.equal(sha256(await fs.readFile(txtOutput)), originalHash);

const invalid = run(invalidInput, "srt", invalidOutput);
assert.equal(invalid.status, 2);
assert.match(invalid.stderr, /invalid_time_range/);
await assert.rejects(fs.access(invalidOutput));

const preservedBytes = "owner:preserve\n";
await fs.writeFile(preservedOutput, preservedBytes, "utf8");
await assert.rejects(
  writeExclusive(preservedOutput, "loser:replace\n"),
  (error) => error.code === "output_exists",
);
assert.equal(await fs.readFile(preservedOutput, "utf8"), preservedBytes);

const spawnRun = () =>
  new Promise((resolve) => {
    const child = spawn(
      process.execPath,
      [cli, "--input", validInput, "--format", "vtt", "--output", concurrentOutput],
      {
        cwd: path.resolve(directory, "../../../../.."),
        stdio: ["ignore", "pipe", "pipe"],
      },
    );
    let stdout = "";
    let stderr = "";
    child.stdout.setEncoding("utf8").on("data", (chunk) => (stdout += chunk));
    child.stderr.setEncoding("utf8").on("data", (chunk) => (stderr += chunk));
    child.on("close", (code) => resolve({ code, stdout, stderr }));
  });

const concurrent = await Promise.all([spawnRun(), spawnRun()]);
assert.deepEqual(
  concurrent.map((result) => result.code).sort(),
  [0, 2],
);
assert.equal(
  concurrent.filter((result) => /output_exists/.test(result.stderr)).length,
  1,
);
assert.equal(await fs.readFile(concurrentOutput, "utf8"), vtt);
assert.equal(
  (await fs.readdir(fixtureDirectory)).some((name) => name.endsWith(".tmp")),
  false,
);

assert.match(txt, /<not markup>/, "plain TXT should preserve literal markup-like text");
assert.doesNotMatch(txt, /&lt;not markup&gt;/);
assert.match(srt, /&lt;not markup&gt;/, "SRT should escape markup-like text");
assert.match(vtt, /&lt;not markup&gt;/, "VTT should escape markup-like text");

console.log(
  JSON.stringify({
    status: "Passed",
    formats: ["txt", "srt", "vtt"],
    segments: normalized.length,
    crossHour: true,
    emptyTextSkipped: true,
    invalidRejected: true,
    overwriteRejected: true,
    concurrentPublishPreservedWinner: true,
    normalizeBoundaryParity: true,
  }),
);
