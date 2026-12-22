#!/usr/bin/env node

import { createHash, randomUUID } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import {
  assemblePageText,
  pageTextState,
} from "./web/pdf-text-index.js";

const MAX_PDF_BYTES = 256 * 1024 * 1024;
const scriptPath = fileURLToPath(import.meta.url);
const scriptDirectory = path.dirname(scriptPath);
const repositoryRoot = path.resolve(scriptDirectory, "../../../..");
const defaultPdfJsRoot = path.join(
  repositoryRoot,
  ".cache",
  "reader-p1",
  "packages",
  "pdfjs-dist",
);

function sha256Hex(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function errorWithCode(code, message, cause = undefined) {
  const error = new Error(message, cause ? { cause } : undefined);
  error.code = code;
  return error;
}

async function requireInputFile(pdfPath) {
  if (!path.isAbsolute(pdfPath)) {
    throw errorWithCode("pdf_path_not_absolute", "--pdf must be an absolute path.");
  }
  let stat;
  try {
    stat = await fs.stat(pdfPath);
  } catch (error) {
    throw errorWithCode("pdf_input_unreadable", "The selected PDF cannot be read.", error);
  }
  if (!stat.isFile()) {
    throw errorWithCode("pdf_input_not_file", "The selected PDF path is not a regular file.");
  }
  if (stat.size <= 0 || stat.size > MAX_PDF_BYTES) {
    throw errorWithCode(
      "pdf_input_size_invalid",
      `The selected PDF must contain 1..${MAX_PDF_BYTES} bytes.`,
    );
  }
  return stat;
}

async function requireFreshOutputPath(outputPath) {
  if (!path.isAbsolute(outputPath)) {
    throw errorWithCode("output_path_not_absolute", "--output must be an absolute path.");
  }
  const parent = path.dirname(outputPath);
  let parentStat;
  try {
    parentStat = await fs.stat(parent);
  } catch (error) {
    throw errorWithCode(
      "output_parent_missing",
      "The output parent directory must already exist.",
      error,
    );
  }
  if (!parentStat.isDirectory()) {
    throw errorWithCode(
      "output_parent_not_directory",
      "The output parent must be a directory.",
    );
  }
  try {
    await fs.lstat(outputPath);
    throw errorWithCode("output_exists", "Refusing to overwrite an existing output path.");
  } catch (error) {
    if (error.code !== "ENOENT") throw error;
  }
}

export async function writeExclusiveText(outputPath, text) {
  const temporaryPath = path.join(
    path.dirname(outputPath),
    `.${path.basename(outputPath)}.${process.pid}.${randomUUID()}.tmp`,
  );
  let handle = null;
  let temporaryCreated = false;
  try {
    handle = await fs.open(temporaryPath, "wx", 0o600);
    temporaryCreated = true;
    await handle.writeFile(text, "utf8");
    await handle.sync();
    await handle.close();
    handle = null;
    try {
      await fs.link(temporaryPath, outputPath);
    } catch (error) {
      if (error.code === "EEXIST") {
        throw errorWithCode("output_exists", "Refusing to overwrite an existing output path.", error);
      }
      throw errorWithCode("output_write_failed", "The output file could not be created safely.", error);
    }
  } catch (error) {
    if (error.code === "output_exists" || error.code === "output_write_failed") throw error;
    throw errorWithCode("output_write_failed", "The output file could not be created safely.", error);
  } finally {
    if (handle) {
      const ownedHandle = handle;
      handle = null;
      await ownedHandle.close().catch(() => {});
    }
    if (temporaryCreated) await fs.unlink(temporaryPath).catch(() => {});
  }
}

export async function extractPdfText(pdfPath, options = {}) {
  const pdfjsRoot = path.resolve(options.pdfjsRoot ?? defaultPdfJsRoot);
  const pdfjsEntry = path.join(pdfjsRoot, "legacy", "build", "pdf.mjs");
  const assetUrl = (name) => `${path.join(pdfjsRoot, name).replaceAll("\\", "/")}/`;
  for (const required of [
    pdfjsEntry,
    path.join(pdfjsRoot, "cmaps"),
    path.join(pdfjsRoot, "standard_fonts"),
  ]) {
    try {
      await fs.access(required);
    } catch (error) {
      throw errorWithCode("pdfjs_assets_missing", "The local PDF.js distribution is incomplete.", error);
    }
  }

  await requireInputFile(pdfPath);
  let bytes;
  try {
    bytes = new Uint8Array(await fs.readFile(pdfPath));
  } catch (error) {
    throw errorWithCode("pdf_input_unreadable", "The selected PDF cannot be read.", error);
  }
  const inputFingerprint = {
    bytes: bytes.byteLength,
    sha256: sha256Hex(bytes),
  };

  const pdfjs = await import(pathToFileURL(pdfjsEntry).href);
  const loadingTask = pdfjs.getDocument({
    data: bytes,
    cMapUrl: assetUrl("cmaps"),
    cMapPacked: true,
    standardFontDataUrl: assetUrl("standard_fonts"),
    wasmUrl: assetUrl("wasm"),
    iccUrl: assetUrl("iccs"),
    useWorkerFetch: false,
    isEvalSupported: false,
    disableFontFace: true,
    useSystemFonts: false,
    disableAutoFetch: true,
    disableStream: true,
    enableXfa: false,
    verbosity: 0,
  });

  let document;
  try {
    document = await loadingTask.promise;
  } catch (error) {
    await loadingTask.destroy().catch(() => {});
    throw errorWithCode("pdf_parse_failed", "PDF.js could not parse the selected PDF.", error);
  }

  try {
    let labels = null;
    try {
      labels = await document.getPageLabels();
    } catch {
      labels = null;
    }
    const pageLabels = Array.from(
      { length: document.numPages },
      (_, index) => labels?.[index] ?? null,
    );
    const labelCounts = new Map();
    for (const label of pageLabels) {
      if (label !== null) labelCounts.set(label, (labelCounts.get(label) ?? 0) + 1);
    }

    const pages = [];
    for (let pageIndex0 = 0; pageIndex0 < document.numPages; pageIndex0 += 1) {
      let page;
      try {
        page = await document.getPage(pageIndex0 + 1);
        const textContent = await page.getTextContent();
        const text = assemblePageText(textContent.items);
        const textState = pageTextState(textContent.items);
        const textSha256 = sha256Hex(Buffer.from(text, "utf8"));
        const pageLabel = pageLabels[pageIndex0];
        pages.push({
          pageIndex0,
          pageNumber1: pageIndex0 + 1,
          pageLabel,
          labelOccurrences: pageLabel === null ? null : labelCounts.get(pageLabel),
          labelIsUnique: pageLabel === null ? null : labelCounts.get(pageLabel) === 1,
          textState,
          textItems: textContent.items.length,
          lineCount: text.length === 0 ? 0 : text.split("\n").length,
          text,
          textSha256,
          contentId: `sha256:${textSha256}`,
          locator: {
            format: "pdf",
            pageIndex0,
            pageNumber1: pageIndex0 + 1,
            pageLabel,
          },
        });
      } catch (error) {
        throw errorWithCode(
          "pdf_page_extract_failed",
          `PDF.js could not extract text from pageIndex0=${pageIndex0}.`,
          error,
        );
      } finally {
        try {
          page?.cleanup();
        } catch {
          // Page cleanup is best effort and does not authorize a partial result.
        }
      }
    }

    const textPages = pages.filter((page) => page.textState === "ExtractableText").length;
    return {
      schemaVersion: 1,
      status: "Passed",
      input: inputFingerprint,
      extractor: {
        engine: "PDF.js",
        version: pdfjs.version,
        build: "legacy",
        workerFetch: false,
        systemFonts: false,
        ocr: false,
      },
      pageLabels: {
        available: labels !== null,
        duplicateLabels: [...labelCounts]
          .filter(([, count]) => count > 1)
          .map(([label, count]) => ({ label, count })),
      },
      pages,
      summary: {
        pages: pages.length,
        extractableTextPages: textPages,
        noExtractableTextPages: pages.length - textPages,
      },
    };
  } finally {
    try {
      await document.cleanup();
    } catch {
      // Cleanup is best effort; loadingTask owns the underlying worker lifecycle.
    }
    await loadingTask.destroy().catch(() => {});
  }
}

function usage() {
  return [
    "Usage:",
    "  node PdfTextExtract.mjs --pdf <absolute-pdf-path> [--output <absolute-new-json-path>] [--pdfjs-root <absolute-pdfjs-dist-path>]",
    "",
    "The caller must explicitly select one PDF. No directory scan, download, OCR or product integration occurs.",
  ].join("\n");
}

export function parseArguments(argv) {
  if (argv.length === 1 && (argv[0] === "--help" || argv[0] === "-h")) {
    return { help: true };
  }
  const allowed = new Set(["--pdf", "--output", "--pdfjs-root"]);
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
  const pdf = values.get("--pdf");
  if (!pdf) throw errorWithCode("argument_pdf_required", "--pdf is required.");
  return {
    help: false,
    pdf,
    output: values.get("--output") ?? null,
    pdfjsRoot: values.get("--pdfjs-root") ?? null,
  };
}

const usageErrorCodes = new Set([
  "argument_unknown",
  "argument_value_missing",
  "argument_duplicate",
  "argument_pdf_required",
  "output_path_not_absolute",
  "output_parent_missing",
  "output_parent_not_directory",
  "output_exists",
  "pdf_path_not_absolute",
  "pdf_input_not_file",
  "pdf_input_size_invalid",
]);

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
    if (options.output) await requireFreshOutputPath(options.output);
    const result = await extractPdfText(options.pdf, {
      pdfjsRoot: options.pdfjsRoot ?? undefined,
    });
    const serialized = `${JSON.stringify(result, null, 2)}\n`;
    if (options.output) {
      await writeExclusiveText(options.output, serialized);
      console.log(
        JSON.stringify({
          status: "ok",
          output: path.resolve(options.output),
          pages: result.summary.pages,
          extractableTextPages: result.summary.extractableTextPages,
          noExtractableTextPages: result.summary.noExtractableTextPages,
          documentSha256: result.input.sha256,
        }),
      );
    } else {
      process.stdout.write(serialized);
    }
    return 0;
  } catch (error) {
    console.error(
      JSON.stringify({
        status: "error",
        code: error.code ?? "pdf_extract_failed",
        message: error.message,
      }),
    );
    return usageErrorCodes.has(error.code) ? 2 : 3;
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === scriptPath) {
  process.exitCode = await main(process.argv.slice(2));
}
