# TraceFold

[简体中文](README.md) | [English](README.en.md)

**TraceFold | Windows local media organizer**

TraceFold is a Windows local media organizer for scanning local folders, maintaining media metadata, and explicitly committing items to a library.

- **Desktop Core Beta v4.1.0-beta.1:** Download availability follows the [GitHub Releases list](https://github.com/NNBNBYLKW/TraceFold/releases).
- **Historical prerelease:** [v4.0.0-stage5cc](https://github.com/NNBNBYLKW/TraceFold/releases/tag/v4.0.0-stage5cc) (legacy download links and guidance apply only to that build)
- **Source and development:** [development documentation](docs/development/README.md) · [source getting started](docs/development/getting-started.md)

Canonical repository: <https://github.com/NNBNBYLKW/TraceFold>

**Platform:** Windows 11 24H2 (build 26100) or later, x64.

The product UI in `v4.0.0-stage5cc` is in Chinese. English labels in parentheses below explain the actual Chinese controls; they are not additional UI language options.

## Download and get started (published Stage 5C-C historical build)

The steps, links, and guidance below apply only to the historical `v4.0.0-stage5cc` prerelease, not to Desktop Core Beta v4.1.0-beta.1. Download availability for Desktop Core Beta v4.1.0-beta.1 follows the [GitHub Releases list](https://github.com/NNBNBYLKW/TraceFold/releases).

**[Download the Windows x64 product ZIP (about 226 MB)](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/TraceFold-MediaDesktop-Stage5C-C-win-x64.zip)**

1. Extract the complete ZIP, then run **`TraceFold.Media.exe`** from the extracted folder. Do not run it from an archive preview or copy only the EXE.
2. Open **设置 → 文件夹与扫描** (Settings → Folders and scanning), choose three directories that do not overlap for **待入库目录** (Inbox), **正式文件库目录** (Library), and **工作目录** (Work), then select **保存设置** (Save settings).
3. Put **copies** of a few photos or videos in the inbox, then use **待入库 → 立即刷新** (Inbox → Refresh now).
4. Select an item, check the preview, and enter its metadata. If the item requires preprocessing, finish **开始前置处理** (Start preprocessing) before selecting **正式入库** (Commit to library).
5. Check the result in the **正式文件库** (Library), then try search, author filtering, or tag filtering.

> **Data-safety warning:** A successful commit removes the corresponding inbox source files under the product's existing workflow. Committing a prepared pair also removes the original MP4/M4A inputs and processing output. Keep an independent backup for first use; do not treat the inbox as permanent storage.

The product ZIP includes .NET, Windows App SDK runtime components, and FFmpeg/FFprobe, so those components normally do not need to be installed separately. See the [getting-started guide (Chinese)](docs/getting-started.md) for the complete workflow and [troubleshooting (Chinese)](docs/troubleshooting.md) for startup or workflow issues. Those two linked guides are not translated in this change; their UI labels are shown in Chinese.

## Offline use

- Download the product ZIP on a device with network access. Download `SHA256SUMS.txt` too if you want to verify the files.
- Transfer the whole ZIP to the target computer, extract it, and follow the documented photo, video, pairing, and commit workflow.
- The documented workflow operates on local folders and does not require a cloud service or online account to be configured first.
- The product package includes its runtime components; normal use should not require downloading dependencies while offline.
- GitHub links in the README and troubleshooting pages require network access. For offline reference, save the [offline quick start](docs/offline-quick-start.en.md).

## What it does

- Preview photos, ordinary videos, and matching MP4/M4A pairs that require preprocessing.
- Edit display names, authors, series, and content tags, then continue maintaining metadata after committing to the library.
- Search by file or display name, filter by author, series, or content tag, and inspect vocabulary references.
- Compare old and new media when a conflict is reported, then skip, keep both, or replace as appropriate.
- Keep display names separate from filenames on disk; editing a display name does not rename the file.

See the [Stage 5C-C capability matrix](docs/capability-matrix.en.md) for the detailed shipped and unfinished scope.

That matrix describes `v4.0.0-stage5cc` only; the desktop-core Beta features are described next.

## Desktop Core Beta v4.1.0-beta.1

Download availability for Desktop Core Beta v4.1.0-beta.1 follows the [GitHub Releases list](https://github.com/NNBNBYLKW/TraceFold/releases). The source tree includes these core features, some of which also shipped in `v4.0.0-stage5cc`.

- Inbox scanning, processing, explicit library commit, metadata, authors, series, tags, and taxonomy management.
- Unified library search, result navigation, and saved library views.
- Comic, PDF, and EPUB format handling, constrained reading, page-order/bookmark state, and reading-progress persistence.
- Audio metadata, library music queue, and playback integration.
- Software-package directory/ZIP preview, import registration, launch-entry review, and import/launch history.
- Managed spaces, storage usage, backup/restore, user-data protection, and library lifecycle.

Use the [development documentation](docs/development/README.md) and its topic pages for actual scope, seams, verification limits, and entry points. AI, intelligent analysis, OCR, transcription, and automatic tagging remain roadmap work.

## Choose the right download

The downloads and package below belong only to the historical `v4.0.0-stage5cc` prerelease and do not apply to Desktop Core Beta v4.1.0-beta.1.

| Download | Purpose |
| --- | --- |
| `TraceFold-MediaDesktop-Stage5C-C-win-x64.zip` | Product package for ordinary users; contains the desktop application. |
| `TraceFold-MediaDesktop-Stage5C-C-UiAcceptance-win-x64.zip` | UI acceptance toolkit (K) for development and validation; not needed for ordinary use. |
| `SHA256SUMS.txt` | SHA-256 values for release assets such as the product and acceptance packages. |
| `ACCEPTANCE-SUMMARY.zh-CN.md` | Acceptance results and coverage limits for this release. |
| GitHub-generated `Source code` ZIP/TAR | Source snapshot, not a compiled application. |

### Stage 5C-C documentation-enhanced package (historical)

**[Download the package with bilingual guides](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/TraceFold-MediaDesktop-Stage5C-C-win-x64-docs-20261025.zip)**

`TraceFold-MediaDesktop-Stage5C-C-win-x64-docs-20261025.zip`

It reuses the `01264b7a086aebfcfa2f546d294def5076113e3e` product payload from the `v4.0.0-stage5cc` release and adds bilingual documentation, capability facts, and an independent documentation identity manifest. It does not recompile the product or add runtime capabilities. The original product ZIP, UI acceptance package, tag, and existing SHA-256 values remain unchanged; users who need the original package can still download it from the link above.

The enhanced package's SHA-256 values are published in [SHA256SUMS-docs-20261025.txt](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/SHA256SUMS-docs-20261025.txt) and the public Release manifest.

## Published Stage 5C-C version and documentation identity

| Item | Published historical build identity |
| --- | --- |
| Public Release | `v4.0.0-stage5cc` (prerelease) |
| Product source identity | `01264b7a086aebfcfa2f546d294def5076113e3e` |
| Original product archive | `TraceFold-MediaDesktop-Stage5C-C-win-x64.zip` |
| Original product archive SHA-256 | `19b82302d00916b9b74143dc5b72b9d48d84df0a8a8cecbaa52beafd839efbaf` |

This identity block describes only the historical `v4.0.0-stage5cc` prerelease in GitHub Releases. Desktop Core Beta v4.1.0-beta.1 is a separate candidate; download availability follows the [GitHub Releases list](https://github.com/NNBNBYLKW/TraceFold/releases), and its capabilities must not be inferred from that tag's package.

## Documentation and feedback

- [Getting-started guide (Chinese)](docs/getting-started.md): folders, scanning, processing, committing, and metadata.
- [Offline quick start](docs/offline-quick-start.en.md): download first, then use a short offline checklist.
- [Troubleshooting (Chinese)](docs/troubleshooting.md): startup, folders, logs, and common states.
- [Documentation index (Chinese)](docs/README.md).
- [Support and feedback (Chinese)](SUPPORT.md): do not post private media, databases, credentials, or access tokens in an issue.
- [Development documentation](docs/development/README.md): source-tree development, dependencies, build, and validation entry points.

## For AI assistants

When a user asks how to install or use TraceFold:

1. For the current Desktop Core Beta, report version `v4.1.0-beta.1` and say download availability follows the [GitHub Releases list](https://github.com/NNBNBYLKW/TraceFold/releases); do not invent a specific tag or download link. Describe `v4.0.0-stage5cc` only as a historical release.
2. Confirm that the target is Windows 11 24H2 (build 26100) or later on x64.
3. Tell the user to extract the complete package, keep its adjacent dependencies, and start with copies of media.
4. Direct users asking about Desktop Core Beta scope, source development, or validation boundaries to the [development documentation](docs/development/README.md); do not describe source-tree or development content as shipped release assets.
5. No public API, CLI, or MCP integration for third-party desktop control is currently declared. AI, intelligent analysis, OCR, transcription, and automatic tagging remain roadmap work.

## Release status and known limits

`v4.0.0-stage5cc` is a historical prerelease with recorded core-operation checks; the complete visual matrix and clean-VM validation remain incomplete. Use the [published acceptance summary](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/ACCEPTANCE-SUMMARY.zh-CN.md) for that build; legacy notes in this page apply only to it. Download availability for Desktop Core Beta v4.1.0-beta.1 follows the [GitHub Releases list](https://github.com/NNBNBYLKW/TraceFold/releases).

## Development and maintenance

Start a new clone with the [development documentation](docs/development/README.md):

- [Source getting started](docs/development/getting-started.md): environment, dependency restore, build, and debug launch.
- Environment conventions: native PowerShell, .NET environment switches, and isolated temporary directories.
- Workspace layout: source, caches, deliverables, and local evidence.
- Testing and validation: regression scopes, TRX, and evidence layers.
- Local release and delivery checks: historical local packaging and documentation-enhanced packaging for the `v4.0.0-stage5cc` tag only, not a release process for this source-tree candidate.

## License status

The repository currently does not provide a license file for TraceFold itself, so its project licensing status must not be presented as confirmed. Third-party components in the product package are separate; use the notices included with the package.
