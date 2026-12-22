# Library lifecycle persistence

`EfLibraryLifecycleStore` is the SQLite implementation of the application
`ILibraryLifecycleStore` contract. It does not own a Host or database lifetime.
Each call acquires one current-Host grant through
`ILibraryLifecycleHostGrantFactory`, verifies that the grant's immutable
database path is the exact `MediaDesktopDbContext` connection, and requires the
grant and any mutation use to remain active.

Infrastructure DI registers the current-Host grant factory, store and service
as lazy provider factories. Construction requires the genuine coordinator; each
acquisition requires exactly one current managed or legacy session. No fallback
factory or capability is supplied.

Inspection reads the persisted asset and lifecycle versions, the complete
asset-table path reservation, and type-specific current content identity:

- ordinary files use current file length and SHA-256;
- comic archives use the active comic source-version identity plus current file
  bytes;
- image-directory comics re-index the current directory inventory and compare
  it with the active comic source version.

The current grant owns the same-asset/path mutation gate. An unwired producer
returns `Pending` with no use. No active-operation count or synthetic token is
treated as an exclusive mutex.

An asset-based read first registers its real content use, then re-reads the
asset's current lifecycle and normalized path from the same Host DB while that
use remains held. Missing, non-active or changed rows fail closed before source
access. Failure disposes the actual content use; a resource that cannot confirm
close remains registered and reports both its primary and cleanup failures.

`IngestLifecycleUseGate` registers the single production ingest producer with
that shared registry. Ingest retains the returned read use from before target
work through database commit and cleanup; it does not create a second gate.

Library browsing projects the actual row lifecycle state and version.
`LibraryQuery` defaults to `Active`; explicit `Archived` and `Removed` queries
use the same SQL filter and do not perform availability probes. Active-only
details keep the established full detail path. Non-active
`GetMetadataOnlyDetailsAsync` requires the exact state/version and returns
metadata, size and hash without a relative/full path, preview, source lease or
autoplay reference. Saved views v1 remain Active-only.

Commit rechecks the operation ID and recorded acknowledgement, holds the
mutation use across final inspection and SQLite work, and changes only
`media_assets.lifecycle_state` and `media_assets.lifecycle_version`. The
versioned intent and result receipts are inserted in the same transaction.
Current metadata, content, source graph, references, versions, bookmarks and
progress are not written back.

`LibraryLifecycleOperationCodec` stores bounded versioned JSON. A duplicate
operation with the same preview returns its durable acknowledgement. A
different preview returns `OperationConflict`. An uncertain outcome throws; a
known commit with cleanup failure is reported as `Committed`.

Receipt loading first queries only the two BLOB byte lengths in the active
DbContext transaction. Oversized rows are rejected before payload retrieval;
accepted payloads are fetched through bounded BLOB slices and strict UTF-8
decoded before typed construction.

Receipt decoding always constructs one historical scope instance shared by its
request, intent binding and result binding. A current Host grant may read that
history, and the store may recognize a matching idempotent payload only after
that current grant is active. The historical scope is never relabeled as the
current epoch and cannot itself authorize a new commit.

Store resource close stops at the first failed or unknown close. An ordinary
file stream is attempted before transaction/context, mutation use and Host
grant; the same still-live context, transaction, stream, use and grant remain
reachable instead of being dropped or reported as clean. Pending close facts
fail new store calls closed. An explicit retry advances only after each same
object actually closes. A durable receipt remains the same known committed
operation when post-commit cleanup or its retry fails.

Source and fixture definitions are present. Runtime, Host integration, the
real reader/player/ingest gate, DI composition in a live Host, UI activation
and production database use remain separate acceptance scopes. Test definitions
are not a run result, and no lifecycle mutation is available from a Host until
the genuine grant factory supplies a live same-asset/path use gate.
