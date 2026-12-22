#!/usr/bin/env node

import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { writeExclusiveText } from "./PdfTextExtract.mjs";

const MAX_PDF_BYTES = 256 * 1024 * 1024;
const MAX_EXTRACTION_BYTES = 64 * 1024 * 1024;
const MAX_CORRECTIONS_BYTES = 16 * 1024 * 1024;
const MAX_CORRECTED_TEXT_BYTES = 16 * 1024 * 1024;
const scriptPath = fileURLToPath(import.meta.url);

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function errorWithCode(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

function requireAbsolute(value, name) {
  if (!value || !path.isAbsolute(value)) {
    throw errorWithCode("path_not_absolute", `${name} must be an absolute path.`);
  }
}

async function readInputFile(inputPath, name, maximumBytes) {
  requireAbsolute(inputPath, name);
  let stat;
  try {
    stat = await fs.stat(inputPath);
  } catch (error) {
    throw errorWithCode("input_unreadable", `${name} cannot be read.`, error);
  }
  if (!stat.isFile()) {
    throw errorWithCode("input_not_file", `${name} must be a regular file.`);
  }
  if (stat.size <= 0 || stat.size > maximumBytes) {
    throw errorWithCode("input_size_invalid", `${name} has an invalid size.`);
  }
  let bytes;
  try {
    bytes = await fs.readFile(inputPath);
  } catch (error) {
    throw errorWithCode("input_unreadable", `${name} cannot be read.`, error);
  }
  return {
    bytes,
    bytesCount: bytes.byteLength,
    sha256: sha256(bytes),
  };
}

async function readJsonInput(inputPath, name, maximumBytes) {
  const file = await readInputFile(inputPath, name, maximumBytes);
  try {
    return {
      file,
      value: JSON.parse(file.bytes.toString("utf8")),
    };
  } catch (error) {
    throw errorWithCode("json_invalid", `${name} is not valid JSON.`, error);
  }
}

async function requireFreshOutput(outputPath, argumentName = "--output") {
  requireAbsolute(outputPath, argumentName);
  const parent = path.dirname(outputPath);
  let stat;
  try {
    stat = await fs.stat(parent);
  } catch (error) {
    throw errorWithCode("output_parent_missing", "The output parent must exist.", error);
  }
  if (!stat.isDirectory()) {
    throw errorWithCode("output_parent_not_directory", "The output parent must be a directory.");
  }
  try {
    await fs.lstat(outputPath);
    throw errorWithCode("output_exists", "Refusing to overwrite an existing output path.");
  } catch (error) {
    if (error.code !== "ENOENT") throw error;
  }
}

function requirePageIdentity(page, index) {
  if (
    page.pageIndex0 !== index
    || page.pageNumber1 !== index + 1
    || typeof page.text !== "string"
    || page.locator?.pageIndex0 !== index
    || page.locator?.pageNumber1 !== index + 1
  ) {
    throw errorWithCode(
      "extraction_page_identity_invalid",
      `Extraction page ${index} is not a contiguous physical page record.`,
    );
  }
  const textSha256 = sha256(Buffer.from(page.text, "utf8"));
  if (
    typeof page.textSha256 !== "string"
    || page.textSha256.toLowerCase() !== textSha256
    || page.contentId !== `sha256:${page.textSha256}`
  ) {
    throw errorWithCode(
      "extraction_page_digest_invalid",
      `Extraction page ${index} has an invalid text digest.`,
    );
  }
}

function validateExtraction(extraction) {
  if (
    extraction?.schemaVersion !== 1
    || extraction.status !== "Passed"
    || !Array.isArray(extraction.pages)
    || extraction.pages.length === 0
    || extraction.summary?.pages !== extraction.pages.length
    || !Number.isInteger(extraction.input?.bytes)
    || typeof extraction.input?.sha256 !== "string"
  ) {
    throw errorWithCode("extraction_shape_invalid", "The extracted PDF text document is invalid.");
  }
  extraction.pages.forEach(requirePageIdentity);
  return extraction;
}

function validateCorrections(corrections) {
  if (
    corrections?.schemaVersion !== 1
    || corrections.schema !== "tracefold.pdf-text-proofread.corrections"
    || !Number.isInteger(corrections.pdf?.bytes)
    || typeof corrections.pdf?.sha256 !== "string"
    || !Number.isInteger(corrections.extraction?.bytes)
    || typeof corrections.extraction?.sha256 !== "string"
    || !Array.isArray(corrections.pages)
    || corrections.pages.length === 0
  ) {
    throw errorWithCode("corrections_shape_invalid", "The proofreading correction document is invalid.");
  }
}

function textPreview(value) {
  return value.length <= 240 ? value : `${value.slice(0, 240)}…`;
}

export function locatePhysicalPage(document, pageNumber1) {
  if (!Number.isInteger(pageNumber1) || pageNumber1 < 1) {
    throw errorWithCode("page_number_invalid", "The physical page number must be a positive integer.");
  }
  const page = document?.pages?.[pageNumber1 - 1];
  if (
    !page
    || page.pageNumber1 !== pageNumber1
    || page.pageIndex0 !== pageNumber1 - 1
  ) {
    throw errorWithCode("page_not_found", `Physical page ${pageNumber1} is not present.`);
  }
  return page;
}

export function proofreadExtractedText(extraction, corrections, identities) {
  validateExtraction(extraction);
  validateCorrections(corrections);
  if (
    corrections.pdf.bytes !== identities.pdf.bytes
    || corrections.pdf.sha256.toLowerCase() !== identities.pdf.sha256.toLowerCase()
  ) {
    throw errorWithCode(
      "pdf_identity_mismatch",
      "The corrections target a different PDF byte identity.",
    );
  }
  if (
    corrections.extraction.bytes !== identities.extraction.bytes
    || corrections.extraction.sha256.toLowerCase() !== identities.extraction.sha256.toLowerCase()
  ) {
    throw errorWithCode(
      "extraction_identity_mismatch",
      "The corrections target a different extracted-text document.",
    );
  }
  if (
    extraction.input.bytes !== identities.pdf.bytes
    || extraction.input.sha256.toLowerCase() !== identities.pdf.sha256.toLowerCase()
  ) {
    throw errorWithCode(
      "pdf_identity_mismatch",
      "The extracted text does not belong to the selected PDF.",
    );
  }

  const byPage = new Map();
  const applied = [];
  let correctedBytes = 0;
  for (const correction of corrections.pages) {
    if (
      !Number.isInteger(correction?.pageNumber1)
      || correction.pageNumber1 < 1
      || typeof correction.expectedTextSha256 !== "string"
      || typeof correction.text !== "string"
    ) {
      throw errorWithCode("correction_shape_invalid", "A page correction is invalid.");
    }
    if (byPage.has(correction.pageNumber1)) {
      throw errorWithCode("correction_page_duplicate", "A physical page is corrected more than once.");
    }
    const page = locatePhysicalPage(extraction, correction.pageNumber1);
    if (page.textState !== "ExtractableText") {
      throw errorWithCode(
        "page_not_extractable",
        `Physical page ${correction.pageNumber1} has no extractable text; OCR is not run.`,
      );
    }
    if (
      correction.expectedTextSha256.toLowerCase()
      !== String(page.textSha256).toLowerCase()
    ) {
      throw errorWithCode(
        "stale_page_text",
        `Physical page ${correction.pageNumber1} no longer matches the expected text digest.`,
      );
    }
    if (correction.text.includes("\0")) {
      throw errorWithCode("corrected_text_invalid", "Corrected text cannot contain NUL.");
    }
    correctedBytes += Buffer.byteLength(correction.text, "utf8");
    if (correctedBytes > MAX_CORRECTED_TEXT_BYTES) {
      throw errorWithCode("corrected_text_too_large", "Corrected text exceeds the local limit.");
    }
    byPage.set(correction.pageNumber1, correction);
  }

  const pages = extraction.pages.map((page) => {
    const correction = byPage.get(page.pageNumber1);
    if (!correction) return structuredClone(page);
    const correctedSha256 = sha256(Buffer.from(correction.text, "utf8"));
    return {
      ...structuredClone(page),
      text: correction.text,
      textItems: page.textItems,
      lineCount: correction.text.length === 0 ? 0 : correction.text.split("\n").length,
      textSha256: correctedSha256,
      contentId: `sha256:${correctedSha256}`,
      correction: {
        originalTextSha256: page.textSha256,
        originalTextBytes: Buffer.byteLength(page.text, "utf8"),
        correctedTextBytes: Buffer.byteLength(correction.text, "utf8"),
        originalTextPreview: textPreview(page.text),
        correctedTextPreview: textPreview(correction.text),
      },
    };
  });
  for (const pageNumber1 of [...byPage.keys()].sort((left, right) => left - right)) {
    const page = pages[pageNumber1 - 1];
    applied.push({
      pageIndex0: page.pageIndex0,
      pageNumber1: page.pageNumber1,
      pageLabel: page.pageLabel,
      labelOccurrences: page.labelOccurrences,
      originalTextSha256: page.correction.originalTextSha256,
      correctedTextSha256: page.textSha256,
      correctedTextPreview: page.correction.correctedTextPreview,
    });
  }

  const textPages = pages.filter((page) => page.textState === "ExtractableText").length;
  return {
    schemaVersion: 1,
    schema: "tracefold.pdf-text-proofread.result",
    status: "Passed",
    source: {
      pdf: { bytes: identities.pdf.bytes, sha256: identities.pdf.sha256 },
      extraction: { bytes: identities.extraction.bytes, sha256: identities.extraction.sha256 },
      corrections: { bytes: identities.corrections.bytes, sha256: identities.corrections.sha256 },
    },
    extractor: structuredClone(extraction.extractor),
    pageLabels: structuredClone(extraction.pageLabels),
    pages,
    corrections: applied,
    summary: {
      pages: pages.length,
      correctedPages: applied.length,
      extractableTextPages: textPages,
      noExtractableTextPages: pages.length - textPages,
      ocr: false,
    },
  };
}

export function buildCorrectionTemplate(extraction, identities, pageNumber1) {
  validateExtraction(extraction);
  if (
    extraction.input.bytes !== identities.pdf.bytes
    || extraction.input.sha256.toLowerCase() !== identities.pdf.sha256.toLowerCase()
  ) {
    throw errorWithCode(
      "pdf_identity_mismatch",
      "The extracted text does not belong to the selected PDF.",
    );
  }

  const page = locatePhysicalPage(extraction, pageNumber1);
  if (page.textState !== "ExtractableText") {
    throw errorWithCode(
      "page_not_extractable",
      `Physical page ${pageNumber1} has no extractable text; OCR is not run.`,
    );
  }

  return {
    schema: "tracefold.pdf-text-proofread.corrections",
    schemaVersion: 1,
    pdf: {
      bytes: identities.pdf.bytes,
      sha256: identities.pdf.sha256,
    },
    extraction: {
      bytes: identities.extraction.bytes,
      sha256: identities.extraction.sha256,
    },
    pages: [
      {
        pageNumber1: page.pageNumber1,
        expectedTextSha256: page.textSha256,
        text: page.text,
      },
    ],
    template: {
      status: "edit-text-then-apply",
      physicalPage1: page.pageNumber1,
      instruction: "Edit only pages[0].text, then apply this file with --corrections.",
    },
  };
}

function usage() {
  return [
    "Usage:",
    "  Create a correction template:",
    "    node PdfTextProofread.mjs --pdf <absolute-pdf> --extraction <absolute-extraction-json> --page-number <physical-1-based-page> --template <absolute-new-json>",
    "  Apply an edited template or correction document:",
    "    node PdfTextProofread.mjs --pdf <absolute-pdf> --extraction <absolute-extraction-json> --corrections <absolute-corrections-json> --output <absolute-new-json>",
    "",
    "Template mode binds the selected PDF, extraction file, physical page, original",
    "text digest, and original text. The user changes only pages[0].text.",
    "",
    "Corrections schema accepted by apply mode:",
    JSON.stringify(
      {
        schema: "tracefold.pdf-text-proofread.corrections",
        schemaVersion: 1,
        pdf: { bytes: 123, sha256: "lowercase-or-uppercase-hex" },
        extraction: { bytes: 456, sha256: "lowercase-or-uppercase-hex" },
        pages: [
          {
            pageNumber1: 3,
            expectedTextSha256: "original-page-text-sha256",
            text: "corrected text for physical page 3",
          },
        ],
      },
      null,
      2,
    ),
    "",
    "Physical pageNumber1 is authoritative. pageLabel is display-only. Image-only pages are never OCR'd.",
  ].join("\n");
}

export function parseArguments(argv) {
  if (argv.length === 1 && (argv[0] === "--help" || argv[0] === "-h")) {
    return { help: true };
  }
  const commonArguments = ["--pdf", "--extraction"];
  const applyArguments = ["--corrections", "--output"];
  const templateArguments = ["--page-number", "--template"];
  const allowed = new Set([
    ...commonArguments,
    ...applyArguments,
    ...templateArguments,
  ]);
  const values = new Map();
  for (let index = 0; index < argv.length; index += 2) {
    const name = argv[index];
    const value = argv[index + 1];
    if (!allowed.has(name)) {
      throw errorWithCode("argument_unknown", `Unknown argument: ${name}`);
    }
    if (value === undefined || value.startsWith("--")) {
      throw errorWithCode("argument_value_missing", `Missing value for ${name}.`);
    }
    if (values.has(name)) {
      throw errorWithCode("argument_duplicate", `Duplicate argument: ${name}`);
    }
    values.set(name, value);
  }
  const hasApply = applyArguments.some((name) => values.has(name));
  const hasTemplate = templateArguments.some((name) => values.has(name));
  if (hasApply && hasTemplate) {
    throw errorWithCode(
      "argument_mode_invalid",
      "Apply arguments and template arguments cannot be combined.",
    );
  }
  if (!hasApply && !hasTemplate) {
    throw errorWithCode("argument_mode_invalid", "Select apply mode or template mode.");
  }
  const modeArguments = hasTemplate ? templateArguments : applyArguments;
  for (const required of [...commonArguments, ...modeArguments]) {
    if (!values.has(required)) {
      throw errorWithCode("argument_required", `${required} is required.`);
    }
  }
  return {
    help: false,
    mode: hasTemplate ? "template" : "apply",
    pdf: values.get("--pdf"),
    extraction: values.get("--extraction"),
    corrections: values.get("--corrections"),
    output: values.get("--output"),
    pageNumber1: values.get("--page-number"),
    template: values.get("--template"),
  };
}

const inputErrorCodes = new Set([
  "path_not_absolute",
  "input_unreadable",
  "input_not_file",
  "input_size_invalid",
  "json_invalid",
  "output_parent_missing",
  "output_parent_not_directory",
  "output_exists",
  "extraction_shape_invalid",
  "extraction_page_identity_invalid",
  "extraction_page_digest_invalid",
  "corrections_shape_invalid",
  "correction_shape_invalid",
  "correction_page_duplicate",
  "page_number_invalid",
  "page_not_found",
  "page_not_extractable",
  "stale_page_text",
  "corrected_text_invalid",
  "corrected_text_too_large",
  "pdf_identity_mismatch",
  "extraction_identity_mismatch",
  "argument_unknown",
  "argument_value_missing",
  "argument_duplicate",
  "argument_required",
  "argument_mode_invalid",
]);

async function createCorrectionTemplate(options) {
  await requireFreshOutput(options.template, "--template");
  const pdfBefore = await readInputFile(options.pdf, "--pdf", MAX_PDF_BYTES);
  const extractionInput = await readJsonInput(options.extraction, "--extraction", MAX_EXTRACTION_BYTES);
  if (!/^[1-9]\d*$/.test(options.pageNumber1)) {
    throw errorWithCode("page_number_invalid", "The physical page number must be a positive integer.");
  }
  const pageNumber1 = Number(options.pageNumber1);
  if (!Number.isSafeInteger(pageNumber1)) {
    throw errorWithCode("page_number_invalid", "The physical page number must be a positive integer.");
  }
  const templateDocument = buildCorrectionTemplate(
    extractionInput.value,
    {
      pdf: { bytes: pdfBefore.bytesCount, sha256: pdfBefore.sha256 },
      extraction: { bytes: extractionInput.file.bytesCount, sha256: extractionInput.file.sha256 },
    },
    pageNumber1,
  );
  const pdfAfter = await readInputFile(options.pdf, "--pdf", MAX_PDF_BYTES);
  if (pdfAfter.sha256 !== pdfBefore.sha256) {
    throw errorWithCode("pdf_changed", "The selected PDF changed while creating the template.");
  }

  await writeExclusiveText(options.template, `${JSON.stringify(templateDocument, null, 2)}\n`);
  console.log(
    JSON.stringify({
      status: "ok",
      mode: "template",
      template: path.resolve(options.template),
      pdfSha256: templateDocument.pdf.sha256,
      extractionSha256: templateDocument.extraction.sha256,
      pageNumber1: templateDocument.pages[0].pageNumber1,
      originalTextSha256: templateDocument.pages[0].expectedTextSha256,
      ocr: false,
    }),
  );
}

async function main(argv) {
  let options;
  try {
    options = parseArguments(argv);
  } catch (error) {
    console.error(JSON.stringify({ status: "error", code: error.code, message: error.message }));
    console.error(usage());
    return 2;
  }
  if (options.help) {
    console.log(usage());
    return 0;
  }

  try {
    if (options.mode === "template") {
      await createCorrectionTemplate(options);
      return 0;
    }

    await requireFreshOutput(options.output);
    const pdfBefore = await readInputFile(options.pdf, "--pdf", MAX_PDF_BYTES);
    const extractionInput = await readJsonInput(options.extraction, "--extraction", MAX_EXTRACTION_BYTES);
    const correctionsInput = await readJsonInput(
      options.corrections,
      "--corrections",
      MAX_CORRECTIONS_BYTES,
    );
    const result = proofreadExtractedText(
      extractionInput.value,
      correctionsInput.value,
      {
        pdf: { bytes: pdfBefore.bytesCount, sha256: pdfBefore.sha256 },
        extraction: { bytes: extractionInput.file.bytesCount, sha256: extractionInput.file.sha256 },
        corrections: { bytes: correctionsInput.file.bytesCount, sha256: correctionsInput.file.sha256 },
      },
    );
    const pdfAfter = await readInputFile(options.pdf, "--pdf", MAX_PDF_BYTES);
    if (pdfAfter.sha256 !== pdfBefore.sha256) {
      throw errorWithCode("pdf_changed", "The selected PDF changed during proofreading.");
    }
    const serialized = `${JSON.stringify(result, null, 2)}\n`;
    await writeExclusiveText(options.output, serialized);
    console.log(
      JSON.stringify({
        status: "ok",
        mode: "apply",
        output: path.resolve(options.output),
        pdfSha256: result.source.pdf.sha256,
        extractionSha256: result.source.extraction.sha256,
        correctedPages: result.corrections.map((page) => ({
          pageIndex0: page.pageIndex0,
          pageNumber1: page.pageNumber1,
          correctedTextSha256: page.correctedTextSha256,
        })),
        ocr: false,
      }),
    );
    return 0;
  } catch (error) {
    console.error(
      JSON.stringify({
        status: "error",
        code: error.code ?? "proofread_failed",
        message: error.message,
      }),
    );
    return inputErrorCodes.has(error.code) ? 2 : 3;
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === scriptPath) {
  process.exitCode = await main(process.argv.slice(2));
}
