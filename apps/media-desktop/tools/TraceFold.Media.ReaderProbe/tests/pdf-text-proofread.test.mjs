import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { extractPdfText, writeExclusiveText } from "../PdfTextExtract.mjs";
import { locatePhysicalPage } from "../PdfTextProofread.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const cli = path.resolve(here, "../PdfTextProofread.mjs");
const fixtureDirectory = process.argv[2];
const workDirectory = process.argv[3];
if (
  !fixtureDirectory
  || !path.isAbsolute(fixtureDirectory)
  || !workDirectory
  || !path.isAbsolute(workDirectory)
) {
  console.error(
    "Usage: node --experimental-vm-modules pdf-text-proofread.test.mjs <absolute-fixture-directory> <absolute-new-work-directory>",
  );
  process.exit(2);
}

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

async function exists(value) {
  try {
    await fs.access(value);
    return true;
  } catch {
    return false;
  }
}

assert.equal(await exists(workDirectory), false);
await fs.mkdir(workDirectory, { recursive: false });

const pdfPath = path.join(fixtureDirectory, "text.pdf");
const imageOnlyPdfPath = path.join(fixtureDirectory, "image-only.pdf");
const pdfBytesBefore = await fs.readFile(pdfPath);
const imageOnlyBytesBefore = await fs.readFile(imageOnlyPdfPath);
const extraction = await extractPdfText(pdfPath);
const imageOnlyExtraction = await extractPdfText(imageOnlyPdfPath);
const extractionPath = path.join(workDirectory, "extracted.json");
const imageOnlyExtractionPath = path.join(workDirectory, "image-only-extracted.json");
await writeExclusiveText(extractionPath, `${JSON.stringify(extraction, null, 2)}\n`);
await writeExclusiveText(imageOnlyExtractionPath, `${JSON.stringify(imageOnlyExtraction, null, 2)}\n`);
const extractionBytesBefore = await fs.readFile(extractionPath);
const imageOnlyExtractionBytesBefore = await fs.readFile(imageOnlyExtractionPath);

const physicalPage3 = locatePhysicalPage(extraction, 3);
assert.equal(physicalPage3.pageIndex0, 2);
assert.equal(physicalPage3.pageLabel, "1");
assert.equal(extraction.pages[1].pageLabel, "1");
assert.equal(extraction.pages[1].labelIsUnique, false);
const correctedPageText =
  "人工校对页：Offline PDF sample - source page 3\n第二行：物理页三已校正。";

const run = (pdf, extract, edit, output) =>
  spawnSync(
    process.execPath,
    [
      cli,
      "--pdf",
      pdf,
      "--extraction",
      extract,
      "--corrections",
      edit,
      "--output",
      output,
    ],
    {
      cwd: path.resolve(here, "../../../../.."),
      encoding: "utf8",
      timeout: 30_000,
    },
  );

const runTemplate = (pdf, extract, pageNumber1, template) =>
  spawnSync(
    process.execPath,
    [
      cli,
      "--pdf",
      pdf,
      "--extraction",
      extract,
      "--page-number",
      String(pageNumber1),
      "--template",
      template,
    ],
    {
      cwd: path.resolve(here, "../../../../.."),
      encoding: "utf8",
      timeout: 30_000,
    },
  );

const templatePath = path.join(workDirectory, "corrections-template.json");
const templateRun = runTemplate(pdfPath, extractionPath, 3, templatePath);
assert.equal(templateRun.status, 0, templateRun.stderr);
const templateBytes = await fs.readFile(templatePath);
const template = JSON.parse(templateBytes.toString("utf8"));
assert.equal(template.schema, "tracefold.pdf-text-proofread.corrections");
assert.equal(template.pdf.sha256, extraction.input.sha256);
assert.equal(template.extraction.sha256, sha256(extractionBytesBefore));
assert.equal(template.extraction.bytes, extractionBytesBefore.length);
assert.equal(template.pages.length, 1);
assert.equal(template.pages[0].pageNumber1, 3);
assert.equal(template.pages[0].expectedTextSha256, physicalPage3.textSha256);
assert.equal(template.pages[0].text, physicalPage3.text);
assert.equal(template.template.status, "edit-text-then-apply");

const reusedTemplateRun = runTemplate(pdfPath, extractionPath, 3, templatePath);
assert.equal(reusedTemplateRun.status, 2);
assert.match(reusedTemplateRun.stderr, /output_exists/);
assert.deepEqual(await fs.readFile(templatePath), templateBytes);

const wrongExtractionTemplatePath = path.join(workDirectory, "wrong-extraction-template.json");
const wrongExtractionTemplateRun = runTemplate(
  pdfPath,
  imageOnlyExtractionPath,
  1,
  wrongExtractionTemplatePath,
);
assert.equal(wrongExtractionTemplateRun.status, 2);
assert.match(wrongExtractionTemplateRun.stderr, /pdf_identity_mismatch/);
assert.equal(await exists(wrongExtractionTemplatePath), false);

const corrections = {
  ...template,
  pages: [
    {
      ...template.pages[0],
      text: correctedPageText,
    },
  ],
};
const correctionsPath = path.join(workDirectory, "corrections.json");
await writeExclusiveText(correctionsPath, `${JSON.stringify(corrections, null, 2)}\n`);

const outputPath = path.join(workDirectory, "proofread.json");
const runResult = run(pdfPath, extractionPath, correctionsPath, outputPath);
assert.equal(runResult.status, 0, runResult.stderr);
const outputBytes = await fs.readFile(outputPath);
const corrected = JSON.parse(outputBytes.toString("utf8"));
assert.equal(corrected.status, "Passed");
assert.equal(corrected.source.pdf.sha256, extraction.input.sha256);
assert.equal(corrected.source.extraction.sha256, corrections.extraction.sha256);
assert.equal(corrected.summary.pages, 3);
assert.equal(corrected.summary.correctedPages, 1);
assert.equal(corrected.summary.noExtractableTextPages, 0);
assert.equal(corrected.pages[0].text, extraction.pages[0].text);
assert.equal(corrected.pages[1].text, extraction.pages[1].text);
assert.equal(corrected.pages[2].text, correctedPageText);
assert.equal(corrected.pages[2].pageIndex0, 2);
assert.equal(corrected.pages[2].pageNumber1, 3);
assert.equal(corrected.pages[2].pageLabel, "1");
assert.equal(corrected.pages[2].correction.originalTextSha256, physicalPage3.textSha256);
assert.equal(corrected.pages[2].textSha256, sha256(Buffer.from(correctedPageText, "utf8")));
assert.equal(corrected.corrections[0].pageNumber1, 3);
assert.equal(corrected.extractor.ocr, false);

const reusedRun = run(pdfPath, extractionPath, correctionsPath, outputPath);
assert.equal(reusedRun.status, 2);
assert.match(reusedRun.stderr, /output_exists/);
assert.deepEqual(await fs.readFile(outputPath), outputBytes);

const wrongSourcePath = path.join(workDirectory, "wrong-source.json");
await writeExclusiveText(
  wrongSourcePath,
  `${JSON.stringify(
    {
      ...corrections,
      pdf: { ...corrections.pdf, sha256: "0".repeat(64) },
    },
    null,
    2,
  )}\n`,
);
const wrongSourceOutput = path.join(workDirectory, "wrong-source-output.json");
const wrongSourceRun = run(
  pdfPath,
  extractionPath,
  wrongSourcePath,
  wrongSourceOutput,
);
assert.equal(wrongSourceRun.status, 2);
assert.match(wrongSourceRun.stderr, /pdf_identity_mismatch/);
assert.equal(await exists(wrongSourceOutput), false);

const wrongExtractionPath = path.join(workDirectory, "wrong-extraction.json");
await writeExclusiveText(
  wrongExtractionPath,
  `${JSON.stringify(
    {
      ...corrections,
      extraction: { ...corrections.extraction, sha256: "2".repeat(64) },
    },
    null,
    2,
  )}\n`,
);
const wrongExtractionOutput = path.join(workDirectory, "wrong-extraction-output.json");
const wrongExtractionRun = run(
  pdfPath,
  extractionPath,
  wrongExtractionPath,
  wrongExtractionOutput,
);
assert.equal(wrongExtractionRun.status, 2);
assert.match(wrongExtractionRun.stderr, /extraction_identity_mismatch/);
assert.equal(await exists(wrongExtractionOutput), false);

const stalePath = path.join(workDirectory, "stale.json");
await writeExclusiveText(
  stalePath,
  `${JSON.stringify(
    {
      ...corrections,
      pages: [{ ...corrections.pages[0], expectedTextSha256: "1".repeat(64) }],
    },
    null,
    2,
  )}\n`,
);
const staleOutput = path.join(workDirectory, "stale-output.json");
const staleRun = run(
  pdfPath,
  extractionPath,
  stalePath,
  staleOutput,
);
assert.equal(staleRun.status, 2);
assert.match(staleRun.stderr, /stale_page_text/);
assert.equal(await exists(staleOutput), false);

const wrongPagePath = path.join(workDirectory, "wrong-page.json");
await writeExclusiveText(
  wrongPagePath,
  `${JSON.stringify(
    {
      ...corrections,
      pages: [{ ...corrections.pages[0], pageNumber1: 99 }],
    },
    null,
    2,
  )}\n`,
);
const wrongPageOutput = path.join(workDirectory, "wrong-page-output.json");
const wrongPageRun = run(
  pdfPath,
  extractionPath,
  wrongPagePath,
  wrongPageOutput,
);
assert.equal(wrongPageRun.status, 2);
assert.match(wrongPageRun.stderr, /page_not_found/);
assert.equal(await exists(wrongPageOutput), false);

const imageOnlyTemplatePath = path.join(workDirectory, "image-only-template.json");
const imageOnlyRun = runTemplate(
  imageOnlyPdfPath,
  imageOnlyExtractionPath,
  1,
  imageOnlyTemplatePath,
);
assert.equal(imageOnlyRun.status, 2);
assert.match(imageOnlyRun.stderr, /page_not_extractable/);
assert.equal(await exists(imageOnlyTemplatePath), false);

const imageOnlyExtractionBytes = await fs.readFile(imageOnlyExtractionPath);

assert.equal(sha256(await fs.readFile(pdfPath)), sha256(pdfBytesBefore));
assert.equal(sha256(await fs.readFile(imageOnlyPdfPath)), sha256(imageOnlyBytesBefore));
assert.equal(sha256(await fs.readFile(extractionPath)), sha256(extractionBytesBefore));
assert.equal(
  sha256(await fs.readFile(imageOnlyExtractionPath)),
  sha256(imageOnlyExtractionBytesBefore),
);
assert.equal(
  (await fs.readdir(workDirectory)).some((name) => name.endsWith(".tmp")),
  false,
);

console.log(
  JSON.stringify({
    status: "Passed",
    physicalPages: corrected.summary.pages,
    correctedPageNumber1: corrected.corrections[0].pageNumber1,
    correctedPageIndex0: corrected.corrections[0].pageIndex0,
    correctionTemplateCreated: true,
    correctionTemplateReusedOutputRejected: true,
    correctionTemplateAutomaticallyBoundSource: true,
    correctionTemplatePreservedOriginalTextUntilEdited: true,
    correctionTemplateWrongExtractionRejected: true,
    duplicatePageLabelsKeptDistinctPages: true,
    sourceIdentitiesBound: true,
    staleDigestRejected: true,
    wrongSourceRejected: true,
    wrongExtractionRejected: true,
    wrongPageRejected: true,
    reusedOutputRejected: true,
    imageOnlyPageWasNotOcred: true,
  }),
);
