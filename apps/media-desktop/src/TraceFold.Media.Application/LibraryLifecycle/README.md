# Library lifecycle policy

Status: **StoreSourceIntegrationInProgress**. This directory contains an Application policy
service and the store/resource contracts. The EF model and migration
definitions now declare lifecycle state/version on each asset and a versioned
operation-receipt foundation. `EfLibraryLifecycleStore`, its typed receipt codec,
current-Host grant factory and DI now have source implementations. This does not
mean a user/production database was migrated or that a real Host/use gate was
validated. Mutation still requires every actual producer to share the held gate.
Default Library queries and legacy details remain Active-only; explicit
Archived/Removed browsing and details are metadata only. The existing protected
hard removal of confirmed-missing records remains a separate Active-only
operation; this service does not restore a record that that operation already
deleted.

Lifecycle is independent of file availability:

| Action | Allowed source state | Result |
| --- | --- | --- |
| Archive | Active | Archived |
| Remove | Active or Archived | Removed |
| Restore | Archived or Removed | Active |

Remove is logical and recoverable. No asset or reference row is deleted or
recreated. Restore always requests Active; it does not silently restore a former
Archived state, substitute content, create a new ID or reconstruct metadata.
Other transitions are Blocked. A duplicate committed operation returns its
historical confirmation instead of applying the transition again.

## Host binding and preview

`LibraryLifecycleService(store)` is inert. The store instance must belong to one
genuinely admitted Host/session, physical data root and immutable database
binding. It cannot use a mutable global current space. `GetScopeAsync(ct)` is an
explicit producer call; construction reads no scope, file or database.

`LibraryLifecycleHostScope` is a per-Host observation marker. Its values are not
authority, and its public constructor does not acquire an OS lease. A caller
obtains the actual marker from the current store. Preview and Commit compare it
by reference; a second object with the same SpaceId/session values is rejected.
Legacy scope keeps LegacyUnassigned rather than inventing a managed SpaceId.
Every production store call still needs its real live root/session/database
grant. A marker, a request, a hash or a matching root string cannot replace it.

`PreviewAsync(request, ct)` reads without mutating. The request contains that
scope observation, a nonempty operation ID, asset ID, action and expected
metadata/lifecycle versions. A Ready preview binds the exact source state,
target state, actual MetadataVersion/LifecycleVersion, NormalizedRelativePath and
the real content identity. No reference-graph/content/path generation counters
are required or synthesized. File identity uses its actual media/carrier kind,
byte hash and length. Comic identity also includes the real active source row
ID; ImageDirectory uses the complete inventory digest and SourceLength from its
manifest, not page bytes or ZIP compression fields. An unavailable identity is
null/Unknown and Pending, never a guessed version or ID. Versions, identities
and path keys come from the store; the service neither normalizes a filesystem
path nor opens content. NormalizedRelativePath is a database key, not a grant.

Access Unknown, unknown complete-work facts or unknown path occupancy are
Pending. Known denied access is Blocked. Work blocking requires concrete current
Conflict/Ingest/Cleanup/ReaderUse/PlayerUse facts with their IDs; counts of saved
references or queued entries alone are not proof of active work. Retaining
authors, tags, bookmarks, progress or Audio queue references does not itself
block a logical transition. Active facts must associate with this asset or this
path; unrelated playback and bookmark changes do not invalidate the preview.
Work whose association is unknown cannot be assigned an invented asset/path.

All lifecycle states retain their NormalizedRelativePath reservation across the
whole asset table. An Archived or Removed asset still occupies its key. A
missing reservation or another owner is Blocked, and unknown occupancy is
Pending; the service never selects another path. Changed content is Blocked.
Restore additionally requires matching content: Missing or Unknown is Pending.
Archive/Remove can retain a known missing payload without repairing or changing
availability. The existing missing-item hiding rule is unaffected.

## Commit and acknowledgement

The store's current-Host integration uses
`ILibraryLifecycleHostGrantFactory.AcquireAsync(ct)`. This factory is constructed
from the actual already-admitted managed lease or legacy session and fixed Host
DB binding; it retains their resources, without opening a new namespace or
minting permission from paths. The returned `ILibraryLifecycleHostGrant` exposes
observed Scope, DataRoot, LibraryRoot and DatabasePath and an `EnsureActive`
check of its real retained use/parent epoch. Those observations are not grants.
Each store call must hold this actual resource scope across its database work.

Mutation additionally calls that same grant's `TryAcquireMutationAsync(assetId,
normalizedRelativePath, ct)`. Ready requires a genuine
`ILibraryLifecycleMutationUse` with the same Scope/asset/path and a held exclusive
use through final reinspection, transaction and resource closure. The selector
IDs and path come from the current DB and do not authorize another root. Missing
reader/player/ingest integration returns Pending with no mutation use; a zero
drain count or fixture token is insufficient. Production mutation remains
unavailable until the actual participants share that gate; this requirement is
not a permanent placeholder for wiring them. Close DB/source resources first,
then the mutation use, then the Host grant, without disposing their parent Host
or hiding cleanup failure. These resource interfaces are source contracts; the
recorded App fake tests do not verify their native implementation.

`CommitAsync(preview, ct)` rejects an invalid/foreign preview, checks for an
already recorded operation, reads current facts again and compares the entire
binding. Actual MetadataVersion/LifecycleVersion changes require a new review;
real content identity or path changes cannot be silently accepted. Bookmark,
progress and other reference changes are retained as they exist at commit, not
overwritten with a preview snapshot. It then calls
`TryCommitAsync` with the exact reviewed intent. No physical mutation occurs in
the Application service.

The production store must atomically serialize operation replay, all CAS fields,
current admission/access/content/blockers and whole-table path occupancy with
the state change and operation receipt. The same-asset/path use gate must cover
that transaction, including reader/player/ingest admission. An observed drained
count is not a mutex, and unrelated assets must not share a synthetic invalidation
counter. A fresh check in the Application service does not replace the checks
and actual admission held at the transaction boundary.

Only lifecycle state and the actual LifecycleVersion columns change, plus the
operation acknowledgement in the same transaction. Preserve the original asset
ID and the CURRENT metadata/content/reference graph at commit, including all
author/tag/series links, source versions, bookmarks/progress and Audio references.
Never write a preview row or graph back. Metadata changes remain protected by
their real MetadataVersion CAS; unrelated reference changes are not a reason to
invent a whole-library version or build triggers. Restore must not delete/add
rows with a new GUID. Archive/Remove must not free the all-table path key.

Every real lifecycle transition increments LifecycleVersion. Active1 ->
Archived2 -> Active3 therefore rejects a confirmation captured at version 1 even
when metadata, path and content have returned to the same values. A new actual
confirmation at version 3 remains possible. A mere Active-state check does not
prevent this ABA case.

Same operation ID and payload replay the original recorded operation without a
second state change; a different payload is OperationConflict. The result is a
historical acknowledgement, not a claim that the asset still has that state or
version now. In particular, a returned historical scope is not live authority.
After Host replacement, old previews do not authorize Commit; callers can query
`GetOperationAsync(currentScope, operationId, ct)` through the current admitted
store to resolve an uncertain acknowledgement without reapplying the action.

A positive commit acknowledgement stays Committed if cancellation arrives after
the write. A thrown commit/cancellation is Unknown unless the store supplies a
matching typed Committed receipt. `LibraryLifecycleServiceException` retains
the operation ID, phase, commit knowledge, original primary, observed operation
and cleanup failures. Known commit plus cleanup failure remains an exception
with Committed knowledge; it is not rewritten as rollback or success with the
cleanup error hidden. No automatic retry, inverse transition or cleanup is
performed after an uncertain commit. Pre-commit read failures remain failures,
not empty records or false successful transitions.

## Explicit browsing and retention

`LibraryQuery.Create` and the record constructor add an optional final
`LifecycleState` that defaults to Active. The selected state is preserved through
construction; no implicit All-state query is introduced. Cards carry the actual
nullable LifecycleState/LifecycleVersion observations. Non-Active Search does
not load directory settings or probe paths, and clears Availability instead of
claiming Available. Legacy `GetDetailsAsync(assetId)` stays Active-only.

`GetMetadataOnlyDetailsAsync(LibraryMetadataOnlyDetailsRequest, ct)` explicitly
selects Archived/Removed by asset ID, expected state and positive lifecycle
version. `LibraryMetadataOnlyDetailsDto` contains display/metadata facts with no
relative/full path, preview descriptor, stream, source lease or autoplay handle.
Those values do not authorize a Restore. The current admitted lifecycle service
must obtain a fresh scoped Preview/Commit for the actual row and operation ID.
SavedViews schema 1 remains Active-only: non-Active queries are explicitly
rejected on save/update; old JSON decodes Active without new fields/migration.

The existing missing-record confirmation API carries this real version too.
`LibraryAssetDto.LifecycleVersion` and
`LibraryMissingRecordDto.ExpectedLifecycleVersion` are nullable observations:
null is Unknown and cannot authorize deletion. `LibraryRemoveMissingRequest`
requires a positive `ExpectedLifecycleVersion` as its last constructor argument;
there is no default 0/1. Search preserves the actual observation. The UI must
capture it before awaiting confirmation and send it unchanged; the service must
not renew an old approval by reading the current value. The actual store's
preflight and final Active/metadata/path DELETE CAS must compare this same real
version. This is additional stale-confirmation protection; confirmed-missing and
multi-reference protection retain their existing meaning. Registered replacement
confirmations need the equivalent persisted binding through their own pipeline;
that separate integration is not claimed by this Application change.

No delete, move, rename, purge, physical-original cleanup or retention timer is
implemented or authorized by this API. Future D1 integration must preserve
durable lifecycle state, IDs, complete metadata/reference graphs and operation
history. It must not deserialize Host scopes/previews into authority, revive old
writer grants or resume historical physical-deletion tasks. A physical cleanup
feature needs its own admission and safeguards; Removed is not that grant.

Source store/DI/factory and browse declarations are not a completed Host
integration. Actual same-asset/path participant coverage, real resource closure,
fixed-DB/session admission, SQL serialization/reopen behavior, UI and D1 consumer
validation still require their own evidence. In a decoded operation,
Request/Binding/Result share one historical scope object with its original epoch.
Only historical payload comparisons use scope values. Every new Commit still
requires reference equality to the current live scope; a receipt must never be
rewritten with the current epoch to make it authorize another session.

## Validation scope

The recorded Application policy and missing-confirmation unit passed all
58 cases across 39 methods with unchanged bound inputs: lifecycle 49/32 and
missing-record service 9/7. Only these two pure Application classes executed;
the sibling availability class did not. Recorded persistence results remain
separate and do not validate this unit's real store integration. Independently,
the owned SQLite migration/query/missing-record suite passed 37 cases across 29
methods, including the actual lifecycle-version ABA guard. The Desktop check
passed only four exact pure-fake methods covering missing-item version handling
and capture before confirmation. These scopes are not combined into a full D3
result: no production lifecycle store, Host/session admission, physical-root
binding or real UI workflow was established by them. Later Browse/SavedViews,
historical receipt payload comparisons and Comic held-read interfaces/wrappers
and their new definitions have not been compiled or executed as their own unit.
The Application definitions use
memory stores, fake scope observations, JSON serialization of a retained
metadata/reference graph, records, dictionaries, Tasks and cancellation tokens.
They perform no filesystem, SQLite, registry, process, native-root, Host or GUI
operation and have no constructor/static/discovery I/O. A fake atomic section,
reader blocker or successful fake commit does not prove real transaction
isolation, writer exclusion, OS permissions or persistence across a restart.
