# ReaderProbe third-party inputs

This is a local source proof of concept, not a product redistribution approval. All 13 package archive pins, bytes, SHA-256 and registry SHA-512 integrity values are in `assets.lock.json`. `Prepare-Assets.ps1` retains the original packages, finds LICENSE/NOTICE/COPYING/COPYRIGHT members and copies them to the owned cache; copies of the observed notices are retained in this directory's `licenses/`. No lifecycle scripts or downloaded software were executed during preparation. Registry integrity was checked against the pinned values; registry signature/provenance attestations were not independently verified.

| Input | Pin | Observed package declaration / scope |
| --- | --- | --- |
| pdfjs-dist | 6.4.299 | Apache-2.0 core; **not** an umbrella statement for fonts/decoders/profiles |
| @readium/navigator / shared | 2.14.0 / 2.8.0 | BSD-3-Clause |
| @readium/helpers / decorator / guided-navigation | 1.2.1 / 1.3.2 / 1.2.2 | BSD-3-Clause declarations; helpers includes separately licensed text-fragments-polyfill |
| @readium/navigator-html-injectables | 2.9.2 | BSD-3-Clause declaration; includes MIT approx-string-match notice |
| @readium/speech | 0.18.0 | BSD-3-Clause; import-graph dependency, no speech feature invoked |
| @readium/css | 2.0.5 | BSD-3-Clause; matching CSS strings are embedded in navigator's published dist modules |
| css-selector-generator | 3.9.4 | MIT |
| i18next | 26.4.0 | MIT |
| path-browserify | 1.0.1 | MIT; navigator includes a generated internal relative module; matching upstream archive retained for its notice |
| user-agent-data-types | 0.4.2 | MIT; dependency metadata retained, no runtime JS served |
| Microsoft.Web.WebView2 SDK | 1.0.3719.77 | Existing local NuGet LICENSE.txt and NOTICE.txt retained; no Runtime redistributed |
| Microsoft.WindowsAppSDK | 2.3.1 | Existing project package; existing NuGet cache/terms apply, not downloaded or relicensed here |

PDF.js preserves separate notices for CMaps, ICC profiles, Foxit/PDFium and Liberation fonts, QCMS, OpenJPEG and JBIG2 implementations/wrappers. In particular the observed Liberation notice starts with GPL v2 plus stated font exceptions; see the actual `licenses/pdfjs-dist/standard_fonts/LICENSE_LIBERATION`, not a generic Apache label. Decoder/profile notices are retained verbatim. `helpers`'s vendored text-fragments-polyfill has an Apache-2.0 text, and `navigator-html-injectables`'s approx-string-match has an MIT text. The Readium root BSD text is supplied separately because two published subpackages omit a root LICENSE member. Archive contents are kept intact, including vendor headers, even when only selected JS/assets become served endpoints.

No separate NOTICE file was observed in the downloaded PDF.js/Readium package trees; this records absence in these distributions, not proof that all upstream or generated subcomponent obligations have been exhaustively audited. Embedded/minified generated code can carry further notices; full transitive/generated redistribution completeness remains **Unknown**. Browser assets are local experimental inputs, not added to the existing product package or release scripts. A later distributor must review the final shipped file set and keep applicable licenses/notices. Generated fixtures contain owned text/PNG; nonembedded CJK font fallback uses the existing machine, and no OS font files are copied.

For an offline package-time technical check, run:

```powershell
pwsh -NoProfile -File .\Verify-VendoredNotices.ps1 -PackageRoot <package-root>
```

The verifier contains an independent required set for the I2 PDF-only package and the P3C ReaderProbe package. It validates the PDF.js core/CMaps/ICC/font/WASM notices, the observed Readium and JavaScript dependency notices, WebView2 SDK LICENSE/NOTICE where applicable, `THIRD-PARTY.md` where applicable, membership of every notice-like file in the package checksum file, and each checksum target's current SHA-256. An absent same-name `THIRD-PARTY.md` in the I2 package is reported as an allowed package-shape difference, not invented as a legal defect. This is a technical inventory check, not a redistribution or legal conclusion.
