# Library lifecycle persistence

Current source includes the EF store, Host-bound grant factory, lifecycle service and Desktop Browse path. The real current-Host lifecycle workflow, held preview/thumbnail read leases and GUI behavior are separate controlled-verification scopes.

## Stored state

`20261029193000_D3LibraryLifecyclePersistence` adds these columns to
`media_assets`:

| Column | Contract |
| --- | --- |
| `lifecycle_state` | `active`, `archived` or `removed`; defaults to `active` |
| `lifecycle_version` | Positive lifecycle revision; starts at `1` |

Existing rows migrate to `active` and lifecycle version `1`. New rows receive
the same database defaults. A SQLite CHECK constraint enforces the three state
values and requires lifecycle version greater than zero. Lifecycle state is
separate from file availability and metadata version.

The existing unique index on `normalized_relative_path` remains table-wide.
Archived and Removed rows therefore keep their path reservation.

## Operation receipts

`library_lifecycle_operations` is the durable receipt foundation:

| Column | Contract |
| --- | --- |
| `operation_id` | Application operation identity; primary key |
| `asset_id` | Historical asset identity; indexed, intentionally not a foreign key |
| `payload_version` | Positive payload schema version; defaults to `1` |
| `intent_json` | Exact reviewed operation intent |
| `result_json` | Durable acknowledgement payload |
| `recorded_at_utc` | Receipt creation time |

The receipt has no foreign key to `media_assets`. This preserves the established
confirmed-missing hard-delete transaction for Active records without cascading
or blocking that deletion when lifecycle history exists. The table is only a
schema foundation; it is not yet a production implementation of operation replay
or atomic lifecycle CAS.

## Read behavior

`LibraryQuery` carries an explicit `Active`, `Archived` or `Removed` selector
and defaults to `Active`. `EfLibraryQueryStore.SearchAsync` returns rows for
exactly that lifecycle state. Active search may load settings and probe file
availability; non-Active search does not read settings or probe paths, and its
cards report no availability observation.

`EfLibraryQueryStore.GetDetailsAsync` remains Active-only. Archived and Removed
selection uses `GetMetadataOnlyDetailsAsync` with the observed metadata version,
lifecycle state and positive lifecycle version. Its result intentionally has no
relative/full path, preview descriptor, source lease or autoplay information.
Unknown lifecycle state or a non-positive lifecycle version cannot authorize
the read.

## Single-asset favorites

`library_favorites` stores at most one current-Host row per `media_assets.Id`,
with `is_favorite`, a positive monotonic `favorite_version` and
`updated_at_utc`. It has no Space, root or path column. EF query projection
supplies a known `false`/`0` only when it has verified that no favorite row
exists; an existing row supplies its actual boolean and positive revision.
The DTO pair remains nullable so other query implementations can report
Unknown, but unknown or mixed observations cannot authorize a favorite action.

`FavoriteFilter=OnlyFavorites` is applied by the provider together with the
other lifecycle/media/metadata/reading-progress predicates before sorting and
returning rows. Results for that filter must all have a verified true,
positive favorite observation. `All` may retain a paired null/null Unknown
observation without hiding or failing ordinary browsing.

The Desktop favorite command is limited to one selected Active asset with a
positive lifecycle revision and a consistent known favorite observation. It
captures the target AssetId, desired favorite state, expected favorite revision,
expected Active lifecycle revision and UI selection/filter intent before its
first await. CAS mismatch, lifecycle mismatch, not-found, unavailable, failure,
unchanged and commit-unknown outcomes remain distinct. A successful
`OnlyFavorites` unfavorite can legitimately remove the current selection during
refresh; stale selection or filter publication must not resurrect it.

Archive and Removed retain the favorite row and revision but this first slice
does not expose favorite mutation in those lifecycle views. Metadata,
page-order and page-progress changes do not alter favorite revision. The
existing explicit confirmed-missing record deletion remains the only added
deletion consumer and removes the current AssetId favorite row in the same
transaction as the guarded parent asset removal.

The favorite and Saved Views schema 3 source passed the exact Desktop
Release/win-x64 production build with 0 warnings and 0 errors. This compile
result does not run tests, SQLite translation, CAS/transaction behavior,
migration application or restart, D1/D2 backup/restore or relocation, Host
close, or UI interaction; it is not functional/full D6 acceptance or
publication.

D1 whole-database backup and D2 database copy preserve the favorite table
naturally; favorite data has no path to rebase. This does not substitute for an
actual old/new backup, restore or relocation compatibility run.

## Existing missing-record removal

`EfLibraryMissingRecordStore` preserves the existing Active plus
`ConfirmedMissing` hard-delete transaction. The confirmation carries the
metadata version and lifecycle version captured from the selected Library row.
A record must be Active and match both confirmed versions when inspected and
when the final delete executes. This rejects an Active 1 → Archived 2 → Active 3
ABA cycle for a stale Active 1 confirmation. Archived or Removed records are
rejected with `library.missing.remove.not_confirmed_missing`; stale lifecycle or
metadata versions return `library.missing.remove.version_conflict`. The asset ID,
metadata/reference graph, path reservation and lifecycle receipts are retained
on rejection.

The final schema uses `ON DELETE RESTRICT` for both
`ebook_bookmarks.asset_id` and `ebook_reading_progress.asset_id`; ordinary
asset deletion cannot silently cascade a user's named E-book bookmarks or
automatic reading progress.
After all existing safety checks pass, the same missing-record transaction
counts and explicitly deletes every bookmark and automatic progress row
attached to that asset. Each delete count must match its prior count before the
asset delete executes. The confirmation dialog and its accessible name state
that the record's E-book bookmarks and automatic reading progress will be
removed with the record. A failure in any count/delete step rolls back the
whole transaction, so a missing file with bookmarks or progress remains
removable rather than becoming permanently blocked.

`library.missing.remove.commit_outcome_unknown` is distinct from a known
PersistenceFailed result. It means the transaction may have committed, but its
outcome was not confirmed after commit was attempted. The UI reports that the
actual state must be reloaded or re-observed; it must not claim that the record
was removed or retained, renew the old captured approval, or retry
automatically. A normally completed transaction remains known successful even
if a later resource close reports separately.

After a known successful missing-record deletion, the Application service makes
one best-effort in-process `LibraryRecordRemoved` notification attempt. A
synchronous subscriber exception is isolated and logged when an optional
logger is available, including isolation of a logging failure; it does not
change the returned committed result and is not retried or compensated. The
notification may reach only a subset of subscribers.

The production Host/D2 preclose path seals the actual favorite and missing
stores before either closes. It verifies the service aliases and requires both
store write gates to be free; an active write returns an unconfirmed resource
instead of closing the Host, and an unconfirmed preclose blocks the Host
Stop/DI path or D2 `Confirmed`/root handoff at that boundary. A failed operation
close retains its original transaction, context and any applicable grant close
chain for a later explicit request rather than retrying automatically. Normal
Host shutdown runs this preclose before `Host.Stop`/DI disposal, and D2 runs it
before reporting `Confirmed` or handing off the root. Once Host Stop/Dispose
has begun, the same `IHost` reuses its original stop task and preserves the
first failure. This is the current source contract; production Host-close
behavior requires separate controlled verification.

The Desktop missing-record command captures asset ID, metadata version, library
root, relative path and the positive lifecycle version before awaiting the
confirmation dialog. After confirmation it submits that immutable snapshot and
does not read the current row to renew the earlier approval. A `null` or
non-positive lifecycle observation is Unknown and leaves removal unavailable.
Missing-list refresh treats lifecycle version as part of row identity, so an
unchanged metadata version, path or timestamps do not preserve a stale selected
row across the ABA cycle.

### Read-only candidate comparison

The missing-record flyout offers candidate comparison only for one selected
Active Library file with a positive lifecycle observation. Image-directory,
software-package, Archived, Removed and rows without a valid stored SHA-256 are
not inferred to be an ordinary-file match.

The Desktop command captures the exact selected row and current Library root,
opens one file picker for one explicitly selected ordinary file, and publishes
nothing after selection, selection generation, page session, startup readiness
or media-Host admission changes. Command cancellation during page unload, list
refresh or selection replacement does not turn a late result into current UI
state.

The Application comparison service does not scan or search the filesystem. It
loads the raw Local Library record, requires the same roots and exact asset,
path, metadata version, lifecycle version, creation time and Active state, and
re-probes that the registered path is still `ConfirmedMissing`. It reads the
candidate once through one read-only file stream, computes its SHA-256 from that
stream, and then repeats the record, root and `ConfirmedMissing` checks before
publishing `Match`, `Mismatch` or `Unverifiable`. A reappearing original, a
changed row/root or a candidate read failure therefore cannot reuse the earlier
observation. Stored SHA-256 text accepts uppercase or lowercase hexadecimal;
invalid values are Unknown.

Comparison reports the stored and read-time byte lengths and SHA-256 values. It
does not update a path, mapping, lifecycle receipt, metadata, favorite state or
any file, and it does not authorize a later write. Candidate equality describes
content at read time only, not a claim that the original registered path exists
or that the record has been repaired. Content equality remains separate from
reassociation eligibility: an unsupported media kind or mislabeled extension
can still produce a read-only `Match`, but `ReassociationEligible` stays false
with `library.missing.reassociation.unsupported_record`.

The result is presented in a read-only status field on the Library page itself,
outside the missing-record Flyout. Closing the Flyout or returning from the
Windows file picker therefore does not hide the result, and reopening the
Flyout is not required. The field remains until an explicit Library/list
refresh, a missing-record selection change, or page/Host invalidation clears it.

The Windows file picker and the application comparison have separate failure
boundaries. A file that the picker itself refuses, for example because the
fixture holds an exclusive lock, is a picker-level precondition and no path is
returned to TraceFold. An `Unverifiable` result means that the application did
receive a path but the candidate changed, disappeared or could not be read
against the still-current missing record. The manual negative fixture does not
ask the user to unlock the file or change permissions.

### One-file reassociation in a managed Library

For one Active, confirmed-missing ordinary static image, single-file
`MediaKind.Comic`, `MediaKind.EBook`, `MediaKind.Audio`, or `MediaKind.Video` in
the current managed Library, an eligible candidate Match can expose a separate
explicit reassociation action on the Library page. Static
images keep the existing
`.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.bmp`, `.tif`, `.tiff`, `.avif`,
`.heic` and `.heif` scope. Electronic books are eligible only when the stored
record is a single file whose exact extension is `.pdf` or `.epub` (compared
case-insensitively); PDF and EPUB cannot cross. Audio records are eligible only
when the stored record has `MediaKind.Audio` and its exact extension is `.wav`,
`.mp3`, `.flac` or `.m4a` (compared case-insensitively). The audio extension
scope is the shared `DirectMediaGroupingRule.AudioExtensions` set, and the old
and target files must have the same extension; `.wav` and `.mp3`, for example,
cannot cross. Video records are eligible only when the stored record has
`MediaKind.Video` and its exact extension is `.mp4`, `.mov`, `.mkv` or `.webm`
(compared case-insensitively). The video extension scope is the shared
`DirectMediaGroupingRule.VideoExtensions` set, and the old and target files must
have the same extension; `.mp4` and `.mov`, for example, cannot cross.
Comic records are eligible only when the stored record has `MediaKind.Comic`
and its exact extension is `.cbz` (compared case-insensitively), matching the
shared `DirectMediaGroupingRule.ComicExtensions` scope; other extensions and
cross-kind records cannot enter. A comic proposal also requires one current
`comic_volumes` row for that same asset in the Active state with a live,
non-retired `CbzArchive` source version belonging to the same asset, matching
stored source length and SHA-256, a valid manifest and current order snapshot,
valid progress and page/order metadata, no unresolved reconciliation, and no
mixed image-directory/CBZ page shape or unknown/corrupt page format. The
read-only comparison probe and the store commit call this same validator, and
the store repeats it under the commit transaction before committing. An
image-directory comic, missing volume, inactive or invalid volume graph, or a
volume that changes state/source after the proposal is not eligible.
The Windows file picker remains unfiltered with `*`; the read-only comparison
and store commit enforce the media-kind and extension policy rather than
guessing from the picker. Comparison and commit share this Application policy so
a proposal
cannot advertise a record that the store will reject as unsupported.

The proposal names the immutable old relative path and the exact selected target
filename. The action is unavailable for Legacy spaces, Archived or Removed
rows, image directories, image-directory comics, comic records without a valid
Active CBZ volume graph, audio or video records with another extension or
media kind, software packages, nested paths, mismatched
extensions, records whose media kind and extension do not match the supported
scope, and records without a valid stored size and SHA-256.

The candidate must be a direct child of the same physical managed Library root.
The production store holds the candidate parent's Win32 directory identity and
compares it to the lifecycle grant's Library root identity, so a drive-letter
picker path can refer to the same volume-GUID-backed root without treating two
case-sensitive sibling directories as the same root. Candidate identity includes
the exact leaf and rejects directories and reparse points. The read-only
comparison returns the canonical volume-GUID parent path plus that leaf in the
proposal; the store independently repeats the physical parent check and uses the
same canonical parent-plus-leaf value for its retained-file identity checks.
The selected file is opened once with read access while write and delete sharing
are denied. Its length and SHA-256 are computed once from that retained stream before the short SQLite
transaction; the transaction does not repeat the long hash.
The target relative leaf is the exact ordinal filename returned by the picker,
not a case-folded or reconstructed spelling; a differently cased sibling on a
case-sensitive directory cannot satisfy the review.

Before commit, the same current-Host content-use registry acquires one mutation
entry for the old and target paths. It uses the existing single registry lock
and one retained use, not two sequential asset locks. Readers, ingest, cleanup,
audio/player uses, ancestors and either path all conflict with that one entry.
The transaction rechecks the current managed scope, fixed Host database, root,
exact asset and metadata/lifecycle versions, Active state, still-missing old
path, unoccupied normalized target path, and active workspace reservations.
In-flight conflict or ingest records reserve the target name in their persistent
`TargetFilename`/expected-path fields even when no AssetId has been assigned.

An accepted operation changes only `ActualFilename`, `RelativePath`,
`NormalizedRelativePath`, `UpdatedAtUtc` and `MetadataVersion = previous + 1`
on that same asset. It preserves AssetId, display name, author/tag/series links,
favorite state and revision, lifecycle state/version, creation time and all
other metadata. For an electronic book, the same asset ID and content identity
also keep its saved reading progress and bookmarks readable after the stored
path changes. For audio, the same asset identity keeps existing queue entries
and saved playback positions attached to that asset; the path operation itself
neither enqueues nor starts playback. For video, the same asset identity keeps
its metadata, series/author/tag links and favorite state attached, and preview
resolution follows the new registered path without decoding or starting
playback as part of the reassociation. For a comic volume, the same asset ID
keeps its active source version, page IDs, displayed order, order history,
progress and bookmarks; reopening through the reader resolves the new registered
path without rewriting or repairing the archive graph. No schema or persistence contract is
added. The physical source and candidate files are not copied, moved, renamed
or deleted. A dedicated durable operation receipt records the old/new path,
versions, content identity and managed root identity; the same operation ID
and payload can replay its committed acknowledgement, while a different payload is
`library.missing.reassociation.operation_conflict`.

An old path that reappears, a changed row/root/candidate, an occupied target,
an active operation, a stale confirmation or an ABA path change is rejected
without a second write. Commit-outcome-unknown remains distinct from a known
rejection, and retained close failure is surfaced rather than converted into a
clean success. The Windows dirty metadata draft, Saved Views operation or media
Host write gate must be settled before the Desktop command is available.
External non-TraceFold processes are outside the cooperative Host registry;
the retained read stream denies write/delete sharing while the check and commit
span is active, but this is not a filesystem-wide transaction.

Missing-record comparisons require the production-supported root-direct child shape: for example `relative_path=expected.png`, with `actual_filename=expected.png` and `normalized_relative_path` normalized by the same rule. Under a volume-GUID Library settings root, a slash-delimited subpath such as `missing/expected.png` is not a direct child and produces `IoUnavailable`; callers must not treat the resulting zero rows as a true match. Candidate comparison distinguishes `Match`, `Mismatch`, and `Unverifiable` (including `library.missing.candidate.unavailable` for a locked file).

## Ingest replacement approval

`ConflictResolutionService` selects the observed
`ConflictMatchRecord.AssetLifecycleVersion` for a registered replacement. That
positive value, together with the asset ID and metadata version, becomes
`IngestExecutionPlan.ReplacementLifecycleVersion`; the inspected target becomes
the plan's path/content snapshot. `EfIngestStore` persists those values on the
`IngestOperationRow`/`IngestOperationRecord`.

Create requires the registered asset to remain Active at the exact expected
metadata and lifecycle versions. Resume compares the persisted operation/plan
against each other, the current Active asset, and the current target path/size/
timestamp/hash while the lifecycle read use is held. A mismatch blocks recovery
before staging. `CommitAsset` performs the final metadata/lifecycle/path CAS
again. A persisted registered replacement without a positive lifecycle version
is recovery-blocked for review; it is never defaulted to version `1` or renewed
from the current row. Real Host/UI activation and complete ingest replacement
acceptance remain separate work.

## Desktop Browse

The Library filter can select Active, Archived or Removed. Non-Active lists skip
thumbnail resolution and media preview/audio selection. Their inspector shows
metadata only, hides preview, playback and edit controls, and keeps reveal and
batch-edit actions disabled. Switching a list or selection does not stop the
independent application-level music session.

The default Active `All` browse, manual unrestricted Active `Image`, `Video`,
`Comic`, `Audio`, `Software`, and `EBook` categories, and Archived and Removed
lists use the same Host-bound `ILibraryPagedQueryService` in 64-row first pages
with a visible Load More action. Active Image and non-Active lists also page
with additional filters. For the other Active categories, search, taxonomy,
missingness, display-name, reading-progress or favorite restrictions and a
saved-view full-browse override select the full `SearchAsync` path. A missing
paged service also falls back to the full query. Reapplying
the same manual unrestricted category condition returns from a saved-view full
publication to paging rather than remaining on a stale full-browse override.
Appending a page preserves existing card objects and selection identities. A
same-query reload re-reads at least
the previously loaded window, then continues until every selected ID is
present or the query is exhausted; the second-page selection is therefore not
cleared merely because the first page omits it.
Query/activity/write/page/Host invalidation retires the cursor, and a late page
cannot append. Ctrl+A loads all remaining pages before the existing grid
`SelectAll`; a query or page transition that cancels that load does not select
the replacement list. Selecting an audio row does not read the full query.
Explicit Play Selected uses the captured current query to construct the complete
audio order, preserving the selected suffix and the existing 512-entry limit;
an existing queue still handles Toggle/SMTC operations from session state.

Archive, logical Remove and Restore all use the registered
`ILibraryLifecycleService` with the selected row's asset identity, metadata
version and positive lifecycle version. The UI closes its own detail preview,
freezes the current Host scope and request, obtains `Preview`, and shows the
confirmation dialog only after that preview is ready. The dialog shows the action,
Host space name and full space ID (or the unassigned legacy workspace), plus
the selected display name, actual filename and asset ID. Cancel is the default.
A mismatched preview or a selection change before commit ends the attempt.
The confirmed operation
commits that exact frozen preview without reading a replacement version or
scope. Only a `Committed` acknowledgement refreshes the list and reports
success; blocked, pending, version-conflict, cancelled and unknown outcomes do
not update the row optimistically. Logical Remove never deletes the disk file,
metadata or path reservation, and all transitions remain restorable where the
state policy permits.

The lifecycle-action preparation path is narrower than a general inspector
reset. It flushes metadata and closes only the Inspector's own image/video
preview and held preview lease; it does not reset the shared ComicReader or
clear the selected asset identity. An open comic therefore remains visible to
the lifecycle content-use registry and can correctly block Archive/Remove as
`ActiveWork`. Ordinary selection, filter and non-Active metadata transitions
retain their existing reader reset behavior.

Starting a later lifecycle-action attempt clears the previous operation receipt
and warning projection before reading scope. If the user cancels at the first
confirmation, no commit is dispatched, the shared ComicReader and selected
asset identity remain intact, and only the Inspector-owned detail preview is
released and cleared. The current fake regression also covers switching away
and back before the cancelled second attempt.

Before closing or mutating anything, the Desktop path compares the captured
selection/reload generations and exact preview read-lease identity. A selection
change, including `A -> B -> A`, cancels the stale action without closing the
newer preview, clearing its metadata inspector, or converting the earlier
approval into approval for the current row.

For a committed result, the Desktop view model retains the durable operation ID
and any resulting issue/warning codes. If the following list refresh is
cancelled or fails, the status keeps both the committed fact and those warnings;
later refresh errors never erase the receipt association.

The Desktop tracked preview resolver registers one Preview producer and obtains
the read use by asset ID rather than a UI-supplied path. The held read lease is
passed to `MediaPreviewControl`; the control closes its image/video streams and
native player resources before disposing that lease. The control subscribes the
presented tracked lease's media-operation cancellation token exactly like a
bare operation lease. Shutdown cancellation enqueues the existing
generation-scoped UI stop, so the held read lease is released before
`MediaDrain` can complete; a late callback for a superseded generation does
nothing. Cancellation and unload paths also release the lease, while a failed
cleanup remains visible instead of being converted into a successful close. If
any player/source/stream/file close is unknown, the control keeps the actual
objects plus the media-operation and lifecycle uses. A read-lease binding
transition disposes directly only when that lease was never applied; an applied
owner is retired through the same gated resource-close path, including when the
control unloads or the binding becomes null. If an unapplied lease's release
fails while a newer binding is current, the control moves that exact lease into
a retirement owner; later stop/retry attempts only the retired object and leaves
the current binding untouched. The held preview wrapper likewise does not
release its lifecycle use when the media-operation lease itself fails to
release; only a confirmed operation close advances to the lifecycle close. If a
preview lookup fails before a held lease is returned, a failed operation/read-use
cleanup remains owned by the resolver as that exact pair and is retried by
resolver disposal rather than being lost behind registry counters.

The thumbnail loader also registers one Thumbnail producer and validates the
descriptor's asset ID and normalized path against the producer's database
observation. Its lifecycle read use spans the file open, `BitmapImage`
`SetSourceAsync` decode, and explicit stream/file close. Microsoft's
[`BitmapSource.SetSourceAsync` documentation](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.media.imaging.bitmapsource.setsourceasync?view=windows-app-sdk-2.0)
shows the source stream being disposed after the awaited decode (checked
2026-10-29), so a fully decoded image that remains visible does not keep the
source path in use. The loader releases the lifecycle use after both resource
closes succeed. If either close is unknown, it stores the exact stream/file and
the operation/lifecycle leases in an internal keeper, does not dispose those
leases, and retries the real close during loader disposal. The same-asset
blocker and shutdown join therefore remain visible until a later close succeeds;
merely completing a decode task is not treated as a successful native/file
close.

The same loader serves both Library cards and Inbox preview cards. Only
`MetadataOwnerKind.MediaAsset` enters the lifecycle producer path. An
`InboxItem` keeps its existing resolver and media-operation admission and never
calls `AcquireForAssetAsync` with an Inbox id; it also does not compare the Inbox
id to a formal asset binding.

Desktop composition also initializes the real audio source/access factory after
the Host starts and before the main window is created. Construction registers
the AudioPlayer producer with the same Host registry but does not open a source,
create a playback session, clear a queue or assert readiness. Preview,
Thumbnail, ComicReader and Ingest consumers are already constructed through the
startup/shutdown consumer graph. The Host retains these singleton consumers, so
opening the corresponding pages is not required to make producer registration
complete. Host disposal releases the consumers before the outer managed or
legacy root admission is released.

Saved Views schema 1, schema 2, schema 3 and schema 4 definitions remain
Active-only. Schema 2 adds `ReadingProgress`; schema 3 adds `FavoriteFilter`.
Schema 4 adds the explicit `HasSavedPosition` reading-progress value while
retaining the comic-only meaning of `InProgress`. Desktop disables
save and update while an Archived or Removed list is selected and explains the
restriction. Applying a saved view submits an Active query rather than
inheriting the current non-Active selector. A known-schema invalid definition
remains visible but cannot be applied; an explicit App API current-query update
may legally replace it, while Desktop UI does not apply or overwrite it.

## Scope and verification limits

The current source implements Active archive, Archived browsing, logical removal and restore, lifecycle history, and missing-record comparison/reassociation for supported media. Physical deletion, rename, move or purge remain outside this slice. Real desktop visual acceptance of the Archived/Removed Load More presentation, real-Host preview/thumbnail lease propagation, end-to-end reader/player/ingest/cleanup admission, and crash recovery still require separate controlled verification. Source registration, a fake store or a filesystem availability probe do not prove those integration points.

The logical remove/restore user flow is self-contained: Active selection → `从文件库移除` → Removed filter → Restore → Active. It does not perform archive acceptance, physical deletion, path release, rename or move.

The formal Library Inspector exposes a read-only lifecycle-history action for the selected asset. It reads committed receipts from the current Host in bounded pages of 20 and shows the recorded action, before/target state, lifecycle version, persisted time and operation ID. “Load older lifecycle operations” continues from a keyset cursor made of the actual row's normalized UTC ticks and stable operation-ID text; `HasMore` is decided by one look-ahead row. Malformed receipts remain in the inspected window and are counted so they cannot stall the cursor or hide a following valid receipt. The query is scoped by indexed `AssetId`, normalizes mixed-offset timestamps to UTC ticks before ordering, and uses the operation ID as the stable tie-breaker. There is no operator field because the persisted receipt does not record one; malformed or unsupported receipts are reported as undecodable rather than guessed. Changing the selected asset, Host or page clears the view, and late older-page results cannot publish into a newer selection or a collapsed panel.

Starting a new Archive or Restore attempt clears the prior operation receipt before preview, disposes the Inspector-owned preview lease and clears preview presentation before opening the confirmation dialog. The cancelled branch returns without calling Commit.

The persistence tests use isolated SQLite and cover migration defaults, path uniqueness, a representative pre-existing comic/audio graph retained across the SQLite table rebuild, database rejection and rollback for invalid lifecycle state/version writes, Active-only query/detail behavior, non-Active missing-removal rejection with retained graph and receipt, stale lifecycle ABA rejection followed by a fresh-version Active missing removal with receipt retention, a post-validation lifecycle change rejected by the final delete CAS with transaction rollback, and receipt identity constraints. A test-only SQLite trigger creates the deterministic in-transaction race; it is fixture code, not a production trigger or database-wide concurrency mechanism. These isolated tests do not prove production Host authorization, concurrency with readers/players/ingest, restart recovery or UI.

Manual ingest-cleanup retry reports the actual cleanup attempt. Only `CleanupResult.Completed == true` produces the completed message. A pending failure keeps the item in `CleanupPending`; `ingest.cleanup_source_changed` reports that the source changed and was not deleted; an unknown or exceptional result asks the user to reload and inspect the item. Cancellation propagates, and a second retry command is unavailable while the first attempt is busy. These outcomes do not weaken exact source identity, hash and deletion protections.

Desktop definitions cover pre-confirmation snapshot capture, ABA refresh selection replacement, Unknown lifecycle denial, non-Active metadata-only selection without thumbnail/detail calls, Archive/logical Remove/Restore state policy, Preview/dialog/Commit ordering, Saved Views Active-only behavior, delayed-scope selection replacement (including the same asset ID), and committed cleanup warnings surviving refresh cancellation or failure. Preview/thumbnail tests use explicit blocked/failing close and retry; they do not instantiate the WinUI control, open the user GUI, exercise a real native player/file handle, or prove target-window shutdown.

Provider translation checks confirm the current filter-only shape translates without SQL `ORDER BY`; a negative control ordering the same query by `DateTimeOffset.CreatedAtUtc` is rejected. This verifies only the provider translation boundary, not database execution, lifecycle commit or UI.
