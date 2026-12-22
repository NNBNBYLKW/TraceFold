# CBZ archive reader checkpoint

`CbzArchiveReader` implements the unchanged `ICbzArchiveReader` FQN. Archive-only contracts are now in `Application/Comics/ComicArchiveContracts.cs`; moving them out of the mutable store/state contract file does not change their names or constructor shapes. `ComicPageIdentity` and `ComicNaturalOrder` are the remaining archive-contract dependencies.

The constructor is inert. `IndexAsync(committedLibraryPath, expectedSha256, expectedLength, ct)` opens only an absolute `.cbz` file for reading. It verifies the immutable source SHA/length and runs a bounded classic-ZIP central-directory/local-header preflight **before** BCL `ZipArchive.Entries` allocation. The archive remains read-only: no extract, create, update, temporary image path, process, or codec installation. Recovery must supply the committed library CBZ, never a cleaned Inbox path.

Default limits, all consumed by the implementation:

| Budget | Default |
|---|---:|
| ZIP members, including directories/ignored metadata | 4096 |
| Archive bytes | 512 MiB |
| Central directory | 8 MiB |
| Encoded member name | 4096 UTF-8 bytes |
| Declared aggregate uncompressed members | 1 GiB |
| Per-member compression ratio | 200 |
| One encoded page | 32 MiB |
| Header per page / aggregate actual header reads | 64 KiB / 16 MiB |
| Width or height / pixel product | 32768 / 64 Mi pixels |
| Outstanding encoded-page buffers per session | 2 |

Classic single-disk stored/deflate ZIP and strict UTF-8/ASCII names are supported. ZIP64, encrypted/multipart archives, unsafe absolute/traversal/backslash names, NFC/case-fold duplicates, symlink/reparse metadata and overlapping local records are rejected explicitly. Non-image metadata is budgeted but never opened; known unsupported image formats are rejected. CBR/RAR/7z/EPUB and image-directory sources are not implemented by this reader.

Original central-directory entry index and original image `SourceOrder` are retained. The initial natural name order is deterministic and culture-independent. PageId uses versioned SHA-256 over the archive source SHA plus original entry index and UTF-8 name, truncated to a Guid. It never uses display ordinal or library path. Identical bytes preserve these ids on an explicit unambiguous relink; changed archive bytes define a different source version and require reconciliation in the store.

`OpenAsync` verifies the file and expected manifest, then keeps the read handle for the session. On Windows `FileShare.Read` denies writers/deletion/replacement while held; this is not an OS sandbox against arbitrary non-cooperating implementations on every platform. `OpenPageAsync(PageId)` reads only that page with a declared-size-plus-one bound, checks ZIP CRC and encoded image structure before exposing a seekable read-only stream. Cancellation is forwarded to IO and checked during parsing/CRC. Disposing the page clears its buffer reference and returns its permit; disposing the session cancels pending reads and waits for its active read before closing the archive. OS IO cancellation latency is not a wall-clock SLA.

PNG/JPEG headers bound dimensions. PNG chunk CRC/order and JPEG marker/scan structure are checked on demand. PNG animation and compressed ancillary metadata (`iCCP`, `zTXt`, `iTXt`) are explicitly unsupported in this first bounded subset; JPEG supports 8-bit baseline/extended-sequential/progressive frame headers. These checks are **not full entropy/pixel decoding**. The Desktop decoder must bound its decoded surface, report decode failure, and avoid marking a failed page read as successful. Pixel limits and the two encoded buffers are not a claim about total process/native-renderer RAM.

Archive SHA is a strong **source-version** identity. ZIP CRC, image chunk CRC, names, lengths and entry positions are not strong **page-content** identity and must never justify an `exact` reconciliation mapping. This reader does not currently emit a per-page strong-content hash; such mappings remain weak/unknown until separately evidenced and reviewed.

New tests under `Infrastructure.Tests/Comics` define natural/source identity, unsafe/ambiguous members, budgets, source change, pre-cancellation, page-permit backpressure/disposal, PNG corruption and the existing repository JPEG fixture. They write only fresh workspace `artifacts/evidence/comic-fixtures/<GUID>` leaves and retain them. Tests are definitions, not executed evidence. The persistence adapter, source-version reconciliation, history/bookmarks and Desktop consumption are separate work in progress; this archive checkpoint does not close all P3A or prove UI decoding.
