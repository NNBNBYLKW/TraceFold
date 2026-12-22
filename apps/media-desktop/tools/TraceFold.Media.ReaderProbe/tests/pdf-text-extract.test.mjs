import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { spawn, spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { extractPdfText, writeExclusiveText } from "../PdfTextExtract.mjs";

const testPath = fileURLToPath(import.meta.url);
const directory = path.dirname(testPath);
const cli = path.resolve(directory, "../PdfTextExtract.mjs");
const fixtureDirectory = process.argv[2];
if (!fixtureDirectory || !path.isAbsolute(fixtureDirectory)) {
  console.error(
    "Usage: node --experimental-vm-modules pdf-text-extract.test.mjs <absolute-fixture-directory>",
  );
  process.exit(2);
}

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

async function exists(file) {
  try {
    await fs.access(file);
    return true;
  } catch {
    return false;
  }
}

const textPdf = path.join(fixtureDirectory, "text.pdf");
const imageOnlyPdf = path.join(fixtureDirectory, "image-only.pdf");
const brokenPdf = path.join(fixtureDirectory, "broken.pdf");
const output = path.join(fixtureDirectory, "extracted-text.json");
const imageOutput = path.join(fixtureDirectory, "extracted-image-only.json");
const brokenOutput = path.join(fixtureDirectory, "broken-output.json");
const preservedOutput = path.join(fixtureDirectory, "preserved-output.json");
const concurrentOutput = path.join(fixtureDirectory, "concurrent-output.json");

for (const target of [
  output,
  imageOutput,
  brokenOutput,
  preservedOutput,
  concurrentOutput,
]) {
  assert.equal(await exists(target), false, `test target must start absent: ${target}`);
}

const text = await extractPdfText(textPdf);
const textInputBytes = await fs.readFile(textPdf);
assert.equal(text.input.bytes, textInputBytes.length);
assert.equal(text.input.sha256, sha256(textInputBytes));
assert.equal(text.status, "Passed");
assert.equal(text.extractor.engine, "PDF.js");
assert.equal(text.extractor.version, "6.4.299");
assert.equal(text.extractor.ocr, false);
assert.equal(text.summary.pages, 3);
assert.equal(text.summary.extractableTextPages, 3);
assert.deepEqual(text.pages.map((page) => page.pageLabel), ["i", "1", "1"]);
assert.deepEqual(text.pages.map((page) => page.pageIndex0), [0, 1, 2]);
assert.deepEqual(text.pages.map((page) => page.pageNumber1), [1, 2, 3]);
assert.deepEqual(text.pages.map((page) => page.labelIsUnique), [true, false, false]);
assert.equal(text.pageLabels.duplicateLabels[0].label, "1");
assert.equal(text.pageLabels.duplicateLabels[0].count, 2);
for (const [index, page] of text.pages.entries()) {
  assert.equal(page.textState, "ExtractableText");
  assert.match(page.text, new RegExp(`TRACEFOLD-TEXT-PAGE-${index + 1}`));
  assert.match(page.text, /第一行：离线提取中文。/);
  assert.match(page.text, /第二行：保留换行与页号。/);
  assert.match(page.text, /\n/);
  assert.equal(page.textSha256, sha256(Buffer.from(page.text, "utf8")));
  assert.equal(page.contentId, `sha256:${page.textSha256}`);
  assert.equal(page.locator.pageIndex0, index);
}

const imageOnly = await extractPdfText(imageOnlyPdf);
const imageOnlyInputBytes = await fs.readFile(imageOnlyPdf);
assert.equal(imageOnly.input.bytes, imageOnlyInputBytes.length);
assert.equal(imageOnly.input.sha256, sha256(imageOnlyInputBytes));
assert.equal(imageOnly.summary.pages, 1);
assert.equal(imageOnly.summary.noExtractableTextPages, 1);
assert.equal(imageOnly.pages[0].textState, "NoExtractableText");
assert.equal(imageOnly.pages[0].text, "");
assert.equal(imageOnly.extractor.ocr, false);

const run = (pdfPath, outputPath) =>
  spawnSync(process.execPath, [cli, "--pdf", pdfPath, "--output", outputPath], {
    cwd: path.resolve(directory, "../../../../.."),
    encoding: "utf8",
    timeout: 30_000,
  });

const textRun = run(textPdf, output);
assert.equal(textRun.status, 0, textRun.stderr);
const writtenText = JSON.parse(await fs.readFile(output, "utf8"));
assert.deepEqual(writtenText, text);
const outputHash = sha256(await fs.readFile(output));

const overwriteRun = run(textPdf, output);
assert.equal(overwriteRun.status, 2);
assert.match(overwriteRun.stderr, /output_exists/);
assert.equal(sha256(await fs.readFile(output)), outputHash);

const imageRun = run(imageOnlyPdf, imageOutput);
assert.equal(imageRun.status, 0, imageRun.stderr);
const writtenImage = JSON.parse(await fs.readFile(imageOutput, "utf8"));
assert.deepEqual(writtenImage, imageOnly);

const brokenRun = run(brokenPdf, brokenOutput);
assert.equal(brokenRun.status, 3);
assert.match(brokenRun.stderr, /pdf_parse_failed/);
assert.equal(await exists(brokenOutput), false);

const preservedBytes = "{owner:preserve}\n";
await fs.writeFile(preservedOutput, preservedBytes, "utf8");
await assert.rejects(
  writeExclusiveText(preservedOutput, "{loser:replace}\n"),
  (error) => error.code === "output_exists",
);
assert.equal(await fs.readFile(preservedOutput, "utf8"), preservedBytes);

const spawnRun = () =>
  new Promise((resolve) => {
    const child = spawn(process.execPath, [cli, "--pdf", textPdf, "--output", concurrentOutput], {
      cwd: path.resolve(directory, "../../../../.."),
      stdio: ["ignore", "pipe", "pipe"],
    });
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
assert.deepEqual(
  JSON.parse(await fs.readFile(concurrentOutput, "utf8")),
  text,
);
assert.equal(
  (await fs.readdir(fixtureDirectory)).some((name) => name.endsWith(".tmp")),
  false,
);

console.log(
  JSON.stringify({
    status: "Passed",
    textPages: text.summary.pages,
    noTextPages: imageOnly.summary.pages,
    duplicateLabels: text.pageLabels.duplicateLabels,
    overwriteRejected: true,
    parseFailureDidNotCreateOutput: true,
    concurrentPublishPreservedWinner: true,
  }),
);
