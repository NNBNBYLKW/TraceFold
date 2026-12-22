import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { createPageDraftStore } from "../web/proofread-drafts.js";
import { composeProofreadText } from "../web/proofread-copy.js";
import { createPageRequestGate } from "../web/proofread-state.js";
import { loadSessionFiles, startServer } from "../PdfTextProofreadUiServer.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const repositoryRoot = path.resolve(here, "../../../../..");
const fixtures = process.argv[2];
const work = process.argv[3];
if (!fixtures || !path.isAbsolute(fixtures) || !work || !path.isAbsolute(work)) {
  throw new Error(
    "Usage: node pdf-text-proofread-ui.test.mjs <absolute-fixture-directory> <absolute-new-work-directory>",
  );
}
if (await fs.stat(work).catch(() => null)) throw new Error("Work directory must not exist.");
await fs.mkdir(work);

const pdfPath = path.join(fixtures, "text.pdf");
const extractionPath = path.join(fixtures, "text.extracted.json");
const imagePdfPath = path.join(fixtures, "image-only.pdf");
const imageExtractionPath = path.join(fixtures, "image-only.extracted.json");
const [pdf, extraction, imagePdf, imageExtraction] = await Promise.all([
  fs.readFile(pdfPath),
  fs.readFile(extractionPath),
  fs.readFile(imagePdfPath),
  fs.readFile(imageExtractionPath),
]);
const pdfSha = createHash("sha256").update(pdf).digest("hex");
const extractionSha = createHash("sha256").update(extraction).digest("hex");
const imagePdfSha = createHash("sha256").update(imagePdf).digest("hex");
const imageExtractionSha = createHash("sha256").update(imageExtraction).digest("hex");
const extractionDocument = JSON.parse(extraction.toString("utf8"));
const imageExtractionDocument = JSON.parse(imageExtraction.toString("utf8"));
const hashCalls = [];
const loaded = await loadSessionFiles(
  { pdfPath, extractionPath },
  (bytes) => {
    hashCalls.push(bytes.length);
    return createHash("sha256").update(bytes).digest("hex");
  },
);
assert.deepEqual(hashCalls, [pdf.length, extraction.length]);
assert.equal(loaded.pdfSha256, pdfSha);
assert.equal(loaded.extractionSha256, extractionSha);
const serverSource = await fs.readFile(
  path.join(here, "../PdfTextProofreadUiServer.mjs"),
  "utf8",
);
assert.doesNotMatch(serverSource, /sha256\(loaded\.pdfBytes\)/);
assert.doesNotMatch(serverSource, /sha256\(loaded\.extractionBytes\)/);
const batchSource = serverSource.slice(
  serverSource.indexOf("function buildBatchCorrections"),
  serverSource.indexOf("async function persistProofreadResult"),
);
assert.match(batchSource, /locatePhysicalPage\(/);
assert.doesNotMatch(batchSource, /buildCorrectionTemplate\(/);

const gate = createPageRequestGate();
const page1 = gate.begin("session-a", 1);
gate.begin("session-a", 3);
assert.equal(gate.accepts(page1, "session-a", 1), false);
assert.equal(gate.accepts(page1, "session-a", 3), false);
const drafts = createPageDraftStore();
drafts.save("session-a", 3, "未导出的草稿");
assert.equal(drafts.get("session-a", 3), "未导出的草稿");
assert.equal(drafts.get("session-a", 1), null);
assert.equal(drafts.get("session-b", 3), null);
assert.equal(drafts.get("session-a", 3), "未导出的草稿");
assert.deepEqual(drafts.snapshot("session-a"), [
  {pageNumber1: 3, text: "未导出的草稿"},
]);
drafts.save("session-a", 3, "原文", "原文");
assert.deepEqual(drafts.snapshot("session-a"), []);
drafts.save("session-a", 3, "未导出的草稿", "原文");
drafts.replaceSession("session-a", [
  {pageNumber1: 1, text: "恢复的旧稿第1页"},
  {pageNumber1: 3, text: "恢复的旧稿第3页"},
]);
assert.deepEqual(drafts.snapshot("session-a"), [
  {pageNumber1: 1, text: "恢复的旧稿第1页"},
  {pageNumber1: 3, text: "恢复的旧稿第3页"},
]);
drafts.replaceSession("session-a", []);
assert.deepEqual(drafts.snapshot("session-a"), []);

const app = await startServer({
  repositoryRoot,
  pdfjsRoot: path.join(repositoryRoot, ".cache", "reader-p1", "packages", "pdfjs-dist"),
  uiRoot: path.join(here, "../web"),
  samples: fixtures,
  results: work,
  port: 0,
});
const request = async (url, options = {}) => {
  const headers = { ...(options.headers ?? {}) };
  if ((options.method ?? "GET") !== "GET" && !headers.Origin) {
    headers.Origin = new URL(url).origin;
  }
  const response = await fetch(url, { ...options, headers });
  const text = await response.text();
  let value;
  try { value = JSON.parse(text); } catch { value = text; }
  return { response, value };
};
try {
  const html = await fetch(app.url);
  assert.equal(html.status, 200);
  const htmlText = await html.text();
  assert.match(htmlText, /PDF 文本校对/);
  assert.match(htmlText, /id="pdf-location-state"/);
  const script = await fetch(`${app.url}app/proofread.js`);
  assert.equal(script.status, 200);
  assert.match(await script.text(), /createPageRequestGate/);
  const searchScript = await fetch(`${app.url}app/proofread-search.js`);
  assert.equal(searchScript.status, 200);
  const searchScriptText = await searchScript.text();
  assert.match(searchScriptText, /searchProofreadPages/);
  assert.match(searchScriptText, /mapPdfTextSearchHitToItems/);
  const stylesheet = await fetch(`${app.url}app/proofread.css`);
  assert.equal(stylesheet.status, 200);
  const stylesheetText = await stylesheet.text();
  assert.match(stylesheetText, /--font-height/);
  assert.match(stylesheetText, /--scale-x/);
  assert.match(stylesheetText, /--rotate/);
  assert.match(stylesheetText, /--min-font-size/);
  assert.match(stylesheetText, /--user-unit/);
  assert.match(
    stylesheetText,
    /data-main-rotation="90"[^}]*rotate\(90deg\)/,
  );
  const copyScript = await fetch(`${app.url}app/proofread-copy.js`);
  assert.equal(copyScript.status, 200);
  assert.match(await copyScript.text(), /composeProofreadText/);
  const zoomScript = await fetch(`${app.url}app/proofread-zoom.js`);
  assert.equal(zoomScript.status, 200);
  assert.match(await zoomScript.text(), /renderScaleForZoom/);
  const pdfjs = await fetch(`${app.url}vendor/pdfjs/build/pdf.mjs`);
  assert.equal(pdfjs.status, 200);
  assert.match(await pdfjs.text(), /class TextLayer/);

  const created = await request(`${app.url}api/sessions`, { method: "POST" });
  assert.equal(created.response.status, 201);
  const sessionId = created.value.sessionId;
  let response = await request(`${app.url}api/sessions/${sessionId}/pdf`, {
    method: "PUT",
    headers: { "Content-Type": "application/pdf" },
    body: pdf,
  });
  assert.equal(response.response.status, 201);
  response = await request(`${app.url}api/sessions/${sessionId}/extraction`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: extraction,
  });
  assert.equal(response.response.status, 201);
  const pages = await request(`${app.url}api/sessions/${sessionId}/pages`);
  assert.equal(pages.response.status, 200);
  assert.equal(pages.value.pages.length, 3);
  assert.equal(pages.value.pages[0].pageLabel, "1");
  assert.equal(pages.value.pages[2].pageLabel, "1");
  assert.equal(pages.value.pages[0].labelOccurrences, 2);
  assert.equal(pages.value.pages[2].labelOccurrences, 2);
  const proofreadPages = await request(
    `${app.url}api/sessions/${sessionId}/proofread-pages`,
  );
  assert.equal(proofreadPages.response.status, 200);
  assert.equal(proofreadPages.value.sessionId, sessionId);
  assert.equal(proofreadPages.value.pdfSha256, pdfSha);
  assert.equal(proofreadPages.value.extractionSha256, extractionSha);
  assert.equal(proofreadPages.value.pages.length, 3);
  assert.equal(proofreadPages.value.pages[0].textState, "ExtractableText");
  assert.equal(
    proofreadPages.value.pages[2].text,
    extractionDocument.pages[2].text,
  );
  const page3 = await request(`${app.url}api/sessions/${sessionId}/page/3`);
  assert.equal(page3.response.status, 200);
  assert.equal(page3.value.pageIndex0, 2);
  const correctedText = "可视校对合成页三\n保留物理页码而不按重复标签选择。";
  const exported = await request(`${app.url}api/sessions/${sessionId}/export`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ pageNumber1: 3, text: correctedText }),
  });
  assert.equal(exported.response.status, 201);
  assert.equal(exported.value.pageNumber1, 3);
  assert.equal(exported.value.pageIndex0, 2);
  const result = await request(`${app.url}${exported.value.downloadUrl.slice(1)}`);
  assert.equal(result.response.status, 200);
  assert.equal(result.value.status, "Passed");
  assert.equal(result.value.pages[2].pageNumber1, 3);
  assert.equal(result.value.pages[2].text, correctedText);
  assert.equal(result.value.source.pdf.sha256, pdfSha);
  assert.equal(result.value.source.extraction.sha256, extractionSha);
  assert.equal(result.value.extractor.ocr, false);

  const pdfOnly = await request(`${app.url}api/sessions`, { method: "POST" });
  const pdfOnlyId = pdfOnly.value.sessionId;
  await request(`${app.url}api/sessions/${pdfOnlyId}/pdf`, {
    method: "PUT",
    headers: {"Content-Type": "application/pdf"},
    body: pdf,
  });
  const [pdfOnlyExtraction, concurrentPdfOnlyExtraction] = await Promise.all([
    request(`${app.url}api/sessions/${pdfOnlyId}/extract-text`, {
      method: "POST",
    }),
    request(`${app.url}api/sessions/${pdfOnlyId}/extract-text`, {
      method: "POST",
    }),
  ]);
  assert.equal(pdfOnlyExtraction.response.status, 200);
  assert.equal(concurrentPdfOnlyExtraction.response.status, 200);
  assert.equal(pdfOnlyExtraction.value.extractionGenerated, true);
  assert.equal(pdfOnlyExtraction.value.pdfSha256, pdfSha);
  assert.equal(pdfOnlyExtraction.value.extractionSha256, extractionSha);
  assert.equal(
    concurrentPdfOnlyExtraction.value.extractionSha256,
    extractionSha,
  );
  assert.equal(pdfOnlyExtraction.value.summary.extractableTextPages, 3);
  const generatedExtraction = await fetch(
    `${app.url}api/sessions/${pdfOnlyId}/extraction`,
  );
  assert.equal(generatedExtraction.status, 200);
  assert.deepEqual(
    Buffer.from(await generatedExtraction.arrayBuffer()),
    extraction,
  );
  const pdfOnlyCorrected = "仅 PDF 自动提取后校对第 3 页";
  const pdfOnlyExport = await request(
    `${app.url}api/sessions/${pdfOnlyId}/export`,
    {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({pageNumber1: 3, text: pdfOnlyCorrected}),
    },
  );
  assert.equal(pdfOnlyExport.response.status, 201);
  const pdfOnlyResult = await request(
    `${app.url}${pdfOnlyExport.value.downloadUrl.slice(1)}`,
  );
  assert.equal(pdfOnlyResult.value.source.extraction.sha256, extractionSha);
  assert.equal(pdfOnlyResult.value.pages[2].text, pdfOnlyCorrected);

  const pdfOnlyResume = await request(`${app.url}api/sessions`, {
    method: "POST",
  });
  const pdfOnlyResumeId = pdfOnlyResume.value.sessionId;
  await request(`${app.url}api/sessions/${pdfOnlyResumeId}/pdf`, {
    method: "PUT",
    headers: {"Content-Type": "application/pdf"},
    body: pdf,
  });
  const pdfOnlyResumeExtraction = await request(
    `${app.url}api/sessions/${pdfOnlyResumeId}/extract-text`,
    {method: "POST"},
  );
  assert.equal(pdfOnlyResumeExtraction.response.status, 200);
  assert.equal(pdfOnlyResumeExtraction.value.extractionSha256, extractionSha);
  const pdfOnlyImported = await request(
    `${app.url}api/sessions/${pdfOnlyResumeId}/import-result`,
    {
      method: "PUT",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify(pdfOnlyResult.value),
    },
  );
  assert.equal(pdfOnlyImported.response.status, 200);
  assert.deepEqual(pdfOnlyImported.value.importedDrafts, [
    {pageNumber1: 3, text: pdfOnlyCorrected},
  ]);

  let enterPublish;
  const publishEntered = new Promise((resolve) => { enterPublish = resolve; });
  let releasePublish;
  const publishGate = new Promise((resolve) => { releasePublish = resolve; });
  let reportJoined;
  const publishJoinObserved = new Promise((resolve) => {
    reportJoined = resolve;
  });
  let failNextPublish = false;
  const gatedExtractionResults = path.join(work, "gated-extraction-results");
  const gatedExtractionApp = await startServer({
    repositoryRoot,
    pdfjsRoot: path.join(
      repositoryRoot,
      ".cache",
      "reader-p1",
      "packages",
      "pdfjs-dist",
    ),
    uiRoot: path.join(here, "../web"),
    samples: fixtures,
    results: gatedExtractionResults,
    port: 0,
    beforePdfTextExtractionPublish: async () => {
      enterPublish();
      await publishGate;
      if (failNextPublish) {
        failNextPublish = false;
        throw new Error("synthetic extraction publish failure");
      }
    },
    onPdfTextExtractionJoin: () => reportJoined(),
  });
  try {
    const gatedSession = await request(
      `${gatedExtractionApp.url}api/sessions`,
      {method: "POST"},
    );
    const gatedId = gatedSession.value.sessionId;
    await request(
      `${gatedExtractionApp.url}api/sessions/${gatedId}/pdf`,
      {
        method: "PUT",
        headers: {"Content-Type": "application/pdf"},
        body: pdf,
      },
    );
    const firstPublishRequest = request(
      `${gatedExtractionApp.url}api/sessions/${gatedId}/extract-text`,
      {method: "POST"},
    );
    await publishEntered;
    const joinedPublishRequest = request(
      `${gatedExtractionApp.url}api/sessions/${gatedId}/extract-text`,
      {method: "POST"},
    );
    await publishJoinObserved;
    releasePublish();
    const [firstPublished, joinedPublished] = await Promise.all([
      firstPublishRequest,
      joinedPublishRequest,
    ]);
    assert.equal(firstPublished.response.status, 200);
    assert.equal(joinedPublished.response.status, 200);
    assert.equal(firstPublished.value.extractionSha256, extractionSha);
    assert.equal(joinedPublished.value.extractionSha256, extractionSha);

    const retrySession = await request(
      `${gatedExtractionApp.url}api/sessions`,
      {method: "POST"},
    );
    const retryId = retrySession.value.sessionId;
    await request(
      `${gatedExtractionApp.url}api/sessions/${retryId}/pdf`,
      {
        method: "PUT",
        headers: {"Content-Type": "application/pdf"},
        body: pdf,
      },
    );
    failNextPublish = true;
    const failedPublish = await request(
      `${gatedExtractionApp.url}api/sessions/${retryId}/extract-text`,
      {method: "POST"},
    );
    assert.equal(failedPublish.response.status, 422);
    assert.equal(
      await fs.stat(path.join(
        gatedExtractionResults,
        "sessions",
        retryId,
        "extraction.json",
      )).catch(() => null),
      null,
    );
    releasePublish();
    const retriedPublish = await request(
      `${gatedExtractionApp.url}api/sessions/${retryId}/extract-text`,
      {method: "POST"},
    );
    assert.equal(retriedPublish.response.status, 200);
    assert.equal(retriedPublish.value.extractionSha256, extractionSha);
  } finally {
    await gatedExtractionApp.close();
  }

  const resumed = await request(`${app.url}api/sessions`, { method: "POST" });
  const resumedId = resumed.value.sessionId;
  await request(`${app.url}api/sessions/${resumedId}/pdf`, {
    method: "PUT",
    headers: { "Content-Type": "application/pdf" },
    body: pdf,
  });
  await request(`${app.url}api/sessions/${resumedId}/extraction`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: extraction,
  });
  const imported = await request(`${app.url}api/sessions/${resumedId}/import-result`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(result.value),
  });
  assert.equal(
    imported.response.status,
    200,
    JSON.stringify(imported.value),
  );
  assert.deepEqual(imported.value.importedDrafts, [
    {pageNumber1: 3, text: correctedText},
  ]);
  assert.deepEqual(imported.value.appliedPageNumbers, [3]);
  assert.deepEqual(imported.value.noOpPageNumbers, []);
  assert.equal(imported.value.rawCorrectionsBytesVerified, false);
  const importedCopy = composeProofreadText(
    proofreadPages.value.pages,
    imported.value.importedDrafts,
  );
  assert.equal(
    importedCopy.text,
    [
      extractionDocument.pages[0].text,
      extractionDocument.pages[1].text,
      correctedText,
    ].join("\n\n"),
  );
  assert.equal(importedCopy.pageCount, 3);
  assert.doesNotMatch(importedCopy.text, /物理第|页标签|ghost-only/);

  const resumedPage1 = "续编会话新增的第1页修订";
  const resumedExport = await request(`${app.url}api/sessions/${resumedId}/export-batch`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      pages: [
        {pageNumber1: 1, text: resumedPage1},
        ...imported.value.importedDrafts,
      ],
    }),
  });
  assert.equal(resumedExport.response.status, 201);
  assert.deepEqual(
    resumedExport.value.correctedPages.map((page) => page.pageNumber1),
    [1, 3],
  );
  const resumedResult = await request(
    `${app.url}${resumedExport.value.downloadUrl.slice(1)}`,
  );
  assert.equal(resumedResult.response.status, 200);
  assert.equal(resumedResult.value.pages[0].text, resumedPage1);
  assert.equal(resumedResult.value.pages[2].text, correctedText);

  const noOpExport = await request(`${app.url}api/sessions/${sessionId}/export`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      pageNumber1: 2,
      text: extractionDocument.pages[1].text,
    }),
  });
  assert.equal(noOpExport.response.status, 201);
  const noOpResult = await request(`${app.url}${noOpExport.value.downloadUrl.slice(1)}`);
  const noOpImported = await request(`${app.url}api/sessions/${resumedId}/import-result`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(noOpResult.value),
  });
  assert.equal(noOpImported.response.status, 200);
  assert.deepEqual(noOpImported.value.importedDrafts, []);
  assert.deepEqual(noOpImported.value.noOpPageNumbers, [2]);

  const wrongPriorSource = structuredClone(result.value);
  wrongPriorSource.source.extraction.sha256 = "0".repeat(64);
  const wrongPrior = await request(`${app.url}api/sessions/${resumedId}/import-result`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(wrongPriorSource),
  });
  assert.equal(wrongPrior.response.status, 422);
  assert.equal(wrongPrior.value.code, "extraction_identity_mismatch");

  const duplicatePrior = structuredClone(result.value);
  duplicatePrior.corrections.push(structuredClone(duplicatePrior.corrections[0]));
  const duplicateImport = await request(
    `${app.url}api/sessions/${resumedId}/import-result`,
    {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(duplicatePrior),
    },
  );
  assert.equal(duplicateImport.response.status, 422);
  assert.equal(duplicateImport.value.code, "correction_page_duplicate");

  const outOfRangePrior = structuredClone(result.value);
  outOfRangePrior.corrections[0].pageNumber1 = 99;
  const outOfRangeImport = await request(
    `${app.url}api/sessions/${resumedId}/import-result`,
    {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(outOfRangePrior),
    },
  );
  assert.equal(outOfRangeImport.response.status, 422);
  assert.equal(outOfRangeImport.value.code, "page_not_found");

  const staleDigestPrior = structuredClone(result.value);
  staleDigestPrior.corrections[0].correctedTextSha256 = "0".repeat(64);
  const staleDigestImport = await request(
    `${app.url}api/sessions/${resumedId}/import-result`,
    {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(staleDigestPrior),
    },
  );
  assert.equal(staleDigestImport.response.status, 422);
  assert.equal(
    staleDigestImport.value.code,
    "prior_result_correction_inconsistent",
  );

  const unrecordedPrior = structuredClone(result.value);
  unrecordedPrior.pages[1].text = "fabricated page two change";
  unrecordedPrior.pages[1].textSha256 = createHash("sha256")
    .update(unrecordedPrior.pages[1].text)
    .digest("hex");
  unrecordedPrior.pages[1].contentId =
    `sha256:${unrecordedPrior.pages[1].textSha256}`;
  const unrecordedImport = await request(
    `${app.url}api/sessions/${resumedId}/import-result`,
    {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(unrecordedPrior),
    },
  );
  assert.equal(unrecordedImport.response.status, 422);
  assert.equal(unrecordedImport.value.code, "prior_result_inconsistent");

  const page1Corrected = "物理第1页批量修订\n重复页标签仍按物理页处理。";
  const page3BatchCorrected = "物理第3页批量修订\n只导出仍然变化的页。";
  const batchExport = await request(`${app.url}api/sessions/${sessionId}/export-batch`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      pages: [
        {pageNumber1: 1, text: page1Corrected},
        {pageNumber1: 2, text: extractionDocument.pages[1].text},
        {pageNumber1: 3, text: page3BatchCorrected},
      ],
    }),
  });
  assert.equal(batchExport.response.status, 201);
  assert.deepEqual(
    batchExport.value.correctedPages.map((page) => page.pageNumber1),
    [1, 3],
  );
  const batchResult = await request(`${app.url}${batchExport.value.downloadUrl.slice(1)}`);
  assert.equal(batchResult.response.status, 200);
  assert.equal(batchResult.value.corrections.length, 2);
  assert.deepEqual(
    batchResult.value.corrections.map((page) => page.pageNumber1),
    [1, 3],
  );
  assert.deepEqual(
    batchResult.value.corrections.map((page) => page.pageLabel),
    ["1", "1"],
  );
  assert.equal(batchResult.value.pages[0].text, page1Corrected);
  assert.equal(batchResult.value.pages[1].text, extractionDocument.pages[1].text);
  assert.equal(batchResult.value.pages[2].text, page3BatchCorrected);
  assert.equal(batchResult.value.summary.correctedPages, 2);

  const noChanges = await request(`${app.url}api/sessions/${sessionId}/export-batch`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      pages: [{pageNumber1: 2, text: extractionDocument.pages[1].text}],
    }),
  });
  assert.equal(noChanges.response.status, 422);
  assert.equal(noChanges.value.code, "no_changes");

  const duplicateBatchPage = await request(`${app.url}api/sessions/${sessionId}/export-batch`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      pages: [
        {pageNumber1: 1, text: "first"},
        {pageNumber1: 1, text: "second"},
      ],
    }),
  });
  assert.equal(duplicateBatchPage.response.status, 422);
  assert.equal(duplicateBatchPage.value.code, "correction_page_duplicate");

  const wrongSession = await request(`${app.url}api/sessions`, { method: "POST" });
  const wrongId = wrongSession.value.sessionId;
  await request(`${app.url}api/sessions/${wrongId}/pdf`, {
    method: "PUT",
    headers: { "Content-Type": "application/pdf" },
    body: pdf,
  });
  const wrong = await request(`${app.url}api/sessions/${wrongId}/extraction`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: imageExtraction,
  });
  assert.equal(wrong.response.status, 422);
  assert.equal(wrong.value.code, "pdf_identity_mismatch");

  const imageSession = await request(`${app.url}api/sessions`, { method: "POST" });
  const imageId = imageSession.value.sessionId;
  await request(`${app.url}api/sessions/${imageId}/pdf`, {
    method: "PUT",
    headers: { "Content-Type": "application/pdf" },
    body: imagePdf,
  });
  await request(`${app.url}api/sessions/${imageId}/extraction`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: imageExtraction,
  });
  const imagePage = await request(`${app.url}api/sessions/${imageId}/page/1`);
  assert.equal(imagePage.response.status, 200);
  assert.equal(imagePage.value.textState, "NoExtractableText");
  const imageExport = await request(`${app.url}api/sessions/${imageId}/export`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ pageNumber1: 1, text: "must not be OCR" }),
  });
  assert.equal(imageExport.response.status, 422);
  assert.equal(imageExport.value.code, "page_not_extractable");
  const imageBatchExport = await request(`${app.url}api/sessions/${imageId}/export-batch`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({pages: [{pageNumber1: 1, text: ""}]}),
  });
  assert.equal(imageBatchExport.response.status, 422);
  assert.equal(imageBatchExport.value.code, "page_not_extractable");

  const attemptedImageText = "must not be imported as OCR";
  const attemptedImageTextSha256 = createHash("sha256")
    .update(attemptedImageText)
    .digest("hex");
  const imageExtractionPage = imageExtractionDocument.pages[0];
  const fabricatedImageResult = {
    schemaVersion: 1,
    schema: "tracefold.pdf-text-proofread.result",
    status: "Passed",
    source: {
      pdf: {bytes: imagePdf.length, sha256: imagePdfSha},
      extraction: {bytes: imageExtraction.length, sha256: imageExtractionSha},
      corrections: {bytes: 1024, sha256: "1".repeat(64)},
    },
    extractor: structuredClone(imageExtractionDocument.extractor),
    pageLabels: structuredClone(imageExtractionDocument.pageLabels),
    pages: [{
      ...structuredClone(imageExtractionPage),
      text: attemptedImageText,
      textSha256: attemptedImageTextSha256,
      contentId: `sha256:${attemptedImageTextSha256}`,
    }],
    corrections: [{
      pageIndex0: 0,
      pageNumber1: 1,
      pageLabel: imageExtractionPage.pageLabel,
      labelOccurrences: imageExtractionPage.labelOccurrences,
      originalTextSha256: imageExtractionPage.textSha256,
      correctedTextSha256: attemptedImageTextSha256,
      correctedTextPreview: attemptedImageText,
    }],
    summary: {
      pages: 1,
      correctedPages: 1,
      extractableTextPages: 0,
      noExtractableTextPages: 1,
      ocr: false,
    },
  };
  const fabricatedImageImport = await request(
    `${app.url}api/sessions/${imageId}/import-result`,
    {
      method: "PUT",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify(fabricatedImageResult),
    },
  );
  assert.equal(fabricatedImageImport.response.status, 422);
  assert.equal(fabricatedImageImport.value.code, "page_not_extractable");

  const imageOnlyPdfSession = await request(`${app.url}api/sessions`, {
    method: "POST",
  });
  const imageOnlyPdfSessionId = imageOnlyPdfSession.value.sessionId;
  await request(`${app.url}api/sessions/${imageOnlyPdfSessionId}/pdf`, {
    method: "PUT",
    headers: {"Content-Type": "application/pdf"},
    body: imagePdf,
  });
  const imageOnlyPdfExtraction = await request(
    `${app.url}api/sessions/${imageOnlyPdfSessionId}/extract-text`,
    {method: "POST"},
  );
  assert.equal(imageOnlyPdfExtraction.response.status, 200);
  assert.equal(imageOnlyPdfExtraction.value.extractionGenerated, true);
  assert.equal(imageOnlyPdfExtraction.value.extractionSha256, imageExtractionSha);
  assert.equal(imageOnlyPdfExtraction.value.summary.extractableTextPages, 0);
  assert.equal(imageOnlyPdfExtraction.value.summary.noExtractableTextPages, 1);
  assert.equal(
    imageOnlyPdfExtraction.value.pages[0].textState,
    "NoExtractableText",
  );
  const imageOnlyPdfPage = await request(
    `${app.url}api/sessions/${imageOnlyPdfSessionId}/page/1`,
  );
  assert.equal(imageOnlyPdfPage.value.text, "");
  assert.equal(imageOnlyPdfPage.value.textState, "NoExtractableText");

  const brokenPdf = Buffer.from("%PDF-1.7\nbroken synthetic PDF\n", "utf8");
  const brokenPdfSession = await request(`${app.url}api/sessions`, {
    method: "POST",
  });
  const brokenPdfSessionId = brokenPdfSession.value.sessionId;
  await request(`${app.url}api/sessions/${brokenPdfSessionId}/pdf`, {
    method: "PUT",
    headers: {"Content-Type": "application/pdf"},
    body: brokenPdf,
  });
  const firstBrokenExtraction = await request(
    `${app.url}api/sessions/${brokenPdfSessionId}/extract-text`,
    {method: "POST"},
  );
  const retryBrokenExtraction = await request(
    `${app.url}api/sessions/${brokenPdfSessionId}/extract-text`,
    {method: "POST"},
  );
  assert.equal(firstBrokenExtraction.response.status, 422);
  assert.equal(firstBrokenExtraction.value.code, "pdf_parse_failed");
  assert.equal(retryBrokenExtraction.response.status, 422);
  assert.equal(retryBrokenExtraction.value.code, "pdf_parse_failed");
  assert.equal(
    await fs.stat(path.join(
      work,
      "sessions",
      brokenPdfSessionId,
      "extraction.json",
    )).catch(() => null),
    null,
  );

  const changedPdfSession = await request(`${app.url}api/sessions`, {
    method: "POST",
  });
  const changedPdfSessionId = changedPdfSession.value.sessionId;
  await request(`${app.url}api/sessions/${changedPdfSessionId}/pdf`, {
    method: "PUT",
    headers: {"Content-Type": "application/pdf"},
    body: pdf,
  });
  await fs.writeFile(
    path.join(work, "sessions", changedPdfSessionId, "source.pdf"),
    imagePdf,
  );
  const changedPdfExtraction = await request(
    `${app.url}api/sessions/${changedPdfSessionId}/extract-text`,
    {method: "POST"},
  );
  assert.equal(changedPdfExtraction.response.status, 422);
  assert.equal(changedPdfExtraction.value.code, "source_changed");

  const limitedResults = path.join(work, "limited-results");
  const limitedApp = await startServer({
    repositoryRoot,
    pdfjsRoot: path.join(repositoryRoot, ".cache", "reader-p1", "packages", "pdfjs-dist"),
    uiRoot: path.join(here, "../web"),
    samples: fixtures,
    results: limitedResults,
    port: 0,
    maxResultBytes: 512,
  });
  try {
    const limitedSession = await request(`${limitedApp.url}api/sessions`, {method: "POST"});
    const limitedId = limitedSession.value.sessionId;
    await request(`${limitedApp.url}api/sessions/${limitedId}/pdf`, {
      method: "PUT",
      headers: {"Content-Type": "application/pdf"},
      body: pdf,
    });
    await request(`${limitedApp.url}api/sessions/${limitedId}/extraction`, {
      method: "PUT",
      headers: {"Content-Type": "application/json"},
      body: extraction,
    });
    const limitedSingle = await request(`${limitedApp.url}api/sessions/${limitedId}/export`, {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({pageNumber1: 3, text: correctedText}),
    });
    assert.equal(limitedSingle.response.status, 422);
    assert.equal(limitedSingle.value.code, "result_too_large");
    const limitedBatch = await request(`${limitedApp.url}api/sessions/${limitedId}/export-batch`, {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({pages: [{pageNumber1: 3, text: correctedText}]}),
    });
    assert.equal(limitedBatch.response.status, 422);
    assert.equal(limitedBatch.value.code, "result_too_large");
    assert.equal(
      await fs.stat(path.join(limitedResults, "sessions", limitedId, "results")).catch(() => null),
      null,
    );
  } finally {
    await limitedApp.close();
  }

  const limitedExtractionResults = path.join(
    work,
    "limited-extraction-results",
  );
  const limitedExtractionApp = await startServer({
    repositoryRoot,
    pdfjsRoot: path.join(
      repositoryRoot,
      ".cache",
      "reader-p1",
      "packages",
      "pdfjs-dist",
    ),
    uiRoot: path.join(here, "../web"),
    samples: fixtures,
    results: limitedExtractionResults,
    port: 0,
    maxExtractionBytes: 128,
  });
  try {
    const limitedExtractionSession = await request(
      `${limitedExtractionApp.url}api/sessions`,
      {method: "POST"},
    );
    const limitedExtractionId = limitedExtractionSession.value.sessionId;
    await request(
      `${limitedExtractionApp.url}api/sessions/${limitedExtractionId}/pdf`,
      {
        method: "PUT",
        headers: {"Content-Type": "application/pdf"},
        body: pdf,
      },
    );
    const limitedExtraction = await request(
      `${limitedExtractionApp.url}api/sessions/${limitedExtractionId}/extract-text`,
      {method: "POST"},
    );
    assert.equal(limitedExtraction.response.status, 422);
    assert.equal(limitedExtraction.value.code, "extraction_too_large");
    assert.equal(
      await fs.stat(path.join(
        limitedExtractionResults,
        "sessions",
        limitedExtractionId,
        "extraction.json",
      )).catch(() => null),
      null,
    );
  } finally {
    await limitedExtractionApp.close();
  }

  const currentPdf = await fs.readFile(pdfPath);
  const currentExtraction = await fs.readFile(extractionPath);
  const currentImagePdf = await fs.readFile(imagePdfPath);
  const currentImageExtraction = await fs.readFile(imageExtractionPath);
  assert.equal(createHash("sha256").update(currentPdf).digest("hex"), pdfSha);
  assert.equal(createHash("sha256").update(currentExtraction).digest("hex"), extractionSha);
  assert.equal(createHash("sha256").update(currentImagePdf).digest("hex"), imagePdfSha);
  assert.equal(createHash("sha256").update(currentImageExtraction).digest("hex"), imageExtractionSha);

  console.log(JSON.stringify({
    status: "Passed",
    pages: pages.value.pages.length,
    duplicateLabel: "1",
    correctedPageNumber1: exported.value.pageNumber1,
    correctedPageIndex0: exported.value.pageIndex0,
    sourceBytesUnchanged: true,
    wrongSourceRejected: true,
    imageOnlyPageNotOcred: true,
    latePageResultRejected: true,
    loadedDigestsComputedOnce: true,
    batchCorrectedPages: batchResult.value.summary.correctedPages,
    batchUnchangedOmitted: true,
    batchDuplicateRejected: true,
    batchUsesDirectPageLookup: true,
    resultLimitUnified: true,
    priorResultImported: true,
    priorSameTextCorrectionOmitted: true,
    priorWrongSourceRejected: true,
    priorDuplicatePageRejected: true,
    priorOutOfRangePageRejected: true,
    priorWrongTextDigestRejected: true,
    priorUnrecordedPageChangeRejected: true,
    priorImageOnlyChangeRejected: true,
    copyAllComposedImportedDraft: true,
    pdfOnlyExtractionConcurrent: true,
    pdfOnlyExtractionJoinedInFlight: true,
    pdfOnlyExtractionRetryAfterPublishFailure: true,
    pdfOnlyExtractionBytesMatched: true,
    pdfOnlyResultResumed: true,
    imageOnlyPdfAcceptedWithoutOcr: true,
    brokenPdfRetryStable: true,
    changedPdfRejected: true,
    extractionLimitRejected: true,
    gui: "NotStarted",
  }));
} finally {
  await app.close();
}
