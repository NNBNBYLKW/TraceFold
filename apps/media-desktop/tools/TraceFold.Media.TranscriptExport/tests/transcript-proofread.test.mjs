import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { spawn, spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const directory = path.dirname(fileURLToPath(import.meta.url));
const proofreadCli = path.resolve(directory, "../TranscriptProofread.mjs");
const exportCli = path.resolve(directory, "../TranscriptExport.mjs");
const fixtureDirectory = process.argv[2];
if (!fixtureDirectory || !path.isAbsolute(fixtureDirectory)) {
  console.error(
    "Usage: node --experimental-vm-modules transcript-proofread.test.mjs <absolute-new-fixture-directory>",
  );
  process.exit(2);
}
await fs.mkdir(fixtureDirectory, { recursive: false });

function sha256(value) {
  return createHash("sha256").update(value).digest("hex");
}

const sourcePath = path.join(fixtureDirectory, "source-segments.json");
const invalidSourcePath = path.join(fixtureDirectory, "invalid-segments.json");
const templatePath = path.join(fixtureDirectory, "corrections-template.json");
const correctionsPath = path.join(fixtureDirectory, "corrections.json");
const correctedPath = path.join(fixtureDirectory, "corrected-segments.json");
const exportedPath = path.join(fixtureDirectory, "corrected.txt");
const mismatchPath = path.join(fixtureDirectory, "mismatch-corrections.json");
const mismatchOutput = path.join(fixtureDirectory, "mismatch-corrected.json");
const preservedPath = path.join(fixtureDirectory, "preserved-corrections.json");
const preservedOutput = path.join(fixtureDirectory, "preserved-corrected.json");
const concurrentOutput = path.join(fixtureDirectory, "concurrent-corrected.json");

const sourceDocument = {
  schemaVersion: 1,
  segments: [
    { startMs: 0, endMs: 1250, text: "第一句。\n第二行。" },
    { startMs: 1250, endMs: 2000, text: "   " },
    { startMs: 3723456, endMs: 3725000, text: "跨小时中文字幕。" },
  ],
};
await fs.writeFile(sourcePath, `${JSON.stringify(sourceDocument, null, 2)}\n`, "utf8");
const originalBytes = await fs.readFile(sourcePath);
const originalHash = sha256(originalBytes);

await fs.writeFile(
  invalidSourcePath,
  `${JSON.stringify({
    schemaVersion: 1,
    segments: [{ startMs: 10, endMs: 10, text: "bad" }],
  }, null, 2)}\n`,
  "utf8",
);

const run = (cli, args) =>
  spawnSync(process.execPath, [cli, ...args], {
    cwd: path.resolve(directory, "../../../../.."),
    encoding: "utf8",
    timeout: 30_000,
  });

const templateRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--template",
  templatePath,
]);
assert.equal(templateRun.status, 0, templateRun.stderr);
assert.equal(sha256(await fs.readFile(sourcePath)), originalHash);
const template = JSON.parse(await fs.readFile(templatePath, "utf8"));
assert.equal(template.sourceSha256, originalHash);
assert.equal(template.corrections.length, 3);
assert.equal(template.corrections[0].expectedStartMs, 0);
assert.equal(template.corrections[0].expectedEndMs, 1250);

template.corrections[0].correctedText = "第一句。\n第二行（已校对）。";
template.corrections[2].correctedText = "跨小时中文字幕（已校对）。";
await fs.writeFile(correctionsPath, `${JSON.stringify(template, null, 2)}\n`, "utf8");

const applyRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--corrections",
  correctionsPath,
  "--output",
  correctedPath,
]);
assert.equal(applyRun.status, 0, applyRun.stderr);
assert.equal(sha256(await fs.readFile(sourcePath)), originalHash);
const corrected = JSON.parse(await fs.readFile(correctedPath, "utf8"));
assert.equal(corrected.segments[0].text, "第一句。\n第二行（已校对）。");
assert.equal(corrected.segments[0].startMs, 0);
assert.equal(corrected.segments[0].endMs, 1250);
assert.equal(corrected.segments[1].text, "   ");
assert.equal(corrected.segments[2].text, "跨小时中文字幕（已校对）。");
assert.equal(corrected.proofreading.correctionsApplied, 2);

const exportRun = run(exportCli, [
  "--input",
  correctedPath,
  "--format",
  "txt",
  "--output",
  exportedPath,
]);
assert.equal(exportRun.status, 0, exportRun.stderr);
const exported = await fs.readFile(exportedPath, "utf8");
assert.match(exported, /第二行（已校对）/);
assert.match(exported, /跨小时中文字幕（已校对）/);
assert.doesNotMatch(exported, /空文本/);

const badSourceTemplate = run(proofreadCli, [
  "--input",
  invalidSourcePath,
  "--template",
  path.join(fixtureDirectory, "invalid-template.json"),
]);
assert.equal(badSourceTemplate.status, 2);
assert.match(badSourceTemplate.stderr, /invalid_time_range/);
await assert.rejects(fs.access(path.join(fixtureDirectory, "invalid-template.json")));

const wrongSource = structuredClone(template);
wrongSource.sourceSha256 = "0".repeat(64);
await fs.writeFile(mismatchPath, `${JSON.stringify(wrongSource, null, 2)}\n`, "utf8");
const wrongSourceRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--corrections",
  mismatchPath,
  "--output",
  mismatchOutput,
]);
assert.equal(wrongSourceRun.status, 2);
assert.match(wrongSourceRun.stderr, /corrections_source_mismatch/);
await assert.rejects(fs.access(mismatchOutput));

const wrongTime = structuredClone(template);
wrongTime.corrections[0].expectedStartMs = 1;
await fs.writeFile(mismatchPath, `${JSON.stringify(wrongTime, null, 2)}\n`, "utf8");
const wrongTimeRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--corrections",
  mismatchPath,
  "--output",
  mismatchOutput,
]);
assert.equal(wrongTimeRun.status, 2);
assert.match(wrongTimeRun.stderr, /correction_time_mismatch/);
await assert.rejects(fs.access(mismatchOutput));

const wrongText = structuredClone(template);
wrongText.corrections[0].expectedText = "different";
await fs.writeFile(mismatchPath, `${JSON.stringify(wrongText, null, 2)}\n`, "utf8");
const wrongTextRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--corrections",
  mismatchPath,
  "--output",
  mismatchOutput,
]);
assert.equal(wrongTextRun.status, 2);
assert.match(wrongTextRun.stderr, /correction_text_mismatch/);
await assert.rejects(fs.access(mismatchOutput));

const duplicate = structuredClone(template);
duplicate.corrections.push(structuredClone(duplicate.corrections[0]));
await fs.writeFile(mismatchPath, `${JSON.stringify(duplicate, null, 2)}\n`, "utf8");
const duplicateRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--corrections",
  mismatchPath,
  "--output",
  mismatchOutput,
]);
assert.equal(duplicateRun.status, 2);
assert.match(duplicateRun.stderr, /correction_duplicate_segment/);
await assert.rejects(fs.access(mismatchOutput));

const injectedTime = structuredClone(template);
injectedTime.corrections[0].startMs = 1;
await fs.writeFile(mismatchPath, `${JSON.stringify(injectedTime, null, 2)}\n`, "utf8");
const injectedTimeRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--corrections",
  mismatchPath,
  "--output",
  mismatchOutput,
]);
assert.equal(injectedTimeRun.status, 2);
assert.match(injectedTimeRun.stderr, /correction_shape_invalid/);
await assert.rejects(fs.access(mismatchOutput));

const preservedBytes = "owner:preserve\n";
await fs.writeFile(preservedPath, preservedBytes, "utf8");
const preservedRun = run(proofreadCli, [
  "--input",
  sourcePath,
  "--corrections",
  correctionsPath,
  "--output",
  preservedPath,
]);
assert.equal(preservedRun.status, 2);
assert.match(preservedRun.stderr, /output_exists/);
assert.equal(await fs.readFile(preservedPath, "utf8"), preservedBytes);

const spawnProofread = () =>
  new Promise((resolve) => {
    const child = spawn(process.execPath, [
      proofreadCli,
      "--input",
      sourcePath,
      "--corrections",
      correctionsPath,
      "--output",
      concurrentOutput,
    ], {
      cwd: path.resolve(directory, "../../../../.."),
      stdio: ["ignore", "pipe", "pipe"],
    });
    let stdout = "";
    let stderr = "";
    child.stdout.setEncoding("utf8").on("data", (chunk) => (stdout += chunk));
    child.stderr.setEncoding("utf8").on("data", (chunk) => (stderr += chunk));
    child.on("close", (code) => resolve({ code, stdout, stderr }));
  });

const concurrent = await Promise.all([spawnProofread(), spawnProofread()]);
assert.deepEqual(concurrent.map((result) => result.code).sort(), [0, 2]);
assert.equal(
  concurrent.filter((result) => /output_exists/.test(result.stderr)).length,
  1,
);
assert.equal(
  JSON.stringify(JSON.parse(await fs.readFile(concurrentOutput, "utf8"))),
  JSON.stringify(corrected),
);
assert.equal(sha256(await fs.readFile(sourcePath)), originalHash);
assert.equal(
  (await fs.readdir(fixtureDirectory)).some((name) => name.endsWith(".tmp")),
  false,
);

console.log(
  JSON.stringify({
    status: "Passed",
    sourceSha256: originalHash,
    templateSegments: template.corrections.length,
    correctionsApplied: corrected.proofreading.correctionsApplied,
    originalPreserved: true,
    timeAndTextCasEnforced: true,
    exportAfterProofread: true,
    concurrentPublishPreservedWinner: true,
  }),
);
