# Managed relocation protocol

`space.json` remains the five-field managed-v1 descriptor with schema version 1 and writer
protocol version 1. It is the sole descriptor authority. Registry metadata contains descriptor
hashes and physical-root references, not a private copy of the descriptor.

`SpaceRegistryCodec` remains the ordinary version-2 wire codec. Its explicit purpose allowlist
does not grow merely because the shared enum acquires a new value. Reading or serializing an
ordinary v2 document does not upgrade it, change its existing wire format, transfer ownership
or start maintenance. `SpaceRegistryV3Codec` is a separate, explicitly selected version-3 codec;
the v2 codec rejects v3 bytes, and the v3 codec rejects v2 bytes rather than repairing them.

The v3 envelope contains the common registry fields once, plus `managedRelocations` and
`retiredRoots`. The common `SpaceRegistryDocument` object is a temporary metadata projection
used to reuse strict validation; it is not persisted as a nested second registry. Migration
purpose is the shared `ManagedSpaceMaintenancePurpose.Relocate`. All fields, enum spellings,
versions and lease-header combinations are strict. The held source registration retains header
version 2; a maintenance journal records header version 3 for its distinct lease. Codec data
alone does not prove either file is open or that a process has a valid maintenance capability.

The journal binds the migration/maintenance identifiers, namespace identity, original source
ownership and source-writer snapshot, header hashes, prospective target parent identity and
strict unresolved components, and input generation/raw registry hash. A prospective target has
no target physical identity or descriptor hash. A target reference is required only after its
creation checkpoint. The future creator must additionally prove exclusive creation and retain
its private native proof before recording that checkpoint; `AlreadyExists` is not adoption.

`SourceReserved` requires the one current source writer to match the journal's complete
snapshot: reference, state, phase, revision, header version and every ordered root reference,
including path, physical ID, unresolved components, purpose, operation and origin parent.
Other sessions block that transition. After the source-drained checkpoint, the business session
must be removed from the common registry while its held lease/used union is retained by the
maintenance owner. A transferred ownership has one current target owner and a retained old-root
reference. Retention is not an undo or a grant to activate the old root.

Inventory/database/review evidence is required by checkpoint; skipped transitions and unknown
publication cannot silently advance. `ReviewInputRegistryGeneration`/`Sha256` describe input
provenance. The owning runtime must publish its sealed checkpoint, read the resulting whole
registry generation/raw SHA and bind the returned immutable review to that actual envelope.
It must not try to embed a hash of an enclosing JSON document into that same document.

The registry reader explicitly recognizes strict v2 and v3 envelopes without upgrading either
on read. Dedicated registry methods create/validate a separate maintenance header and publish
versioned relocation changes under the short lock; ordinary `SpaceRegistryFile.Session.Commit`
still forbids ownership changes. The private source release barrier preserves its original
stream through seal/handoff and prevents the old lease's Dispose from racing a borrowed source.
Bounded owned New-recovery validation has exercised real leases and the dedicated
maintenance implementation. Actual operations still require the genuine private resources;
decoded DTOs, equal IDs and matching hashes are not substitutes. An empty operation counter
also does not prove native preview/thumbnail/media/DB I/O has actually joined.

`SpaceRegistryV3CodecTests` contains only literal/in-memory metadata and JSON/state tests.
It covers v2 wire stability, explicit v3 round-trip, prospective identity timing, strict unknown
version/purpose/shape/header rejection, header-2 source references, a foreign session, ordered
source-snapshot mismatch counterexamples that first pass common v2 validation, required evidence,
retained old ownership references and unknown publication. Test discovery and construction do
no filesystem, native, SID, process, registry, database or Host work. The targeted metadata
checkpoint validation passed 32 cases / 14 methods, including all ten snapshot-mismatch rows.
That metadata-only result does not cover native header/route, owner-slot, transfer, copy,
recovery or Host integration. Separate owned validation below covers a bounded New path;
Old/partial continuation and actual old-Host drain remain unverified. Metadata equality
and hashes are not private held capabilities or proof of a quiet window.

`SpaceRegistryFile.Recovery` supplies an internal provisional lease-resource step. Under one
short existing-namespace session it checks the exact selected migration/epoch/raw hash and
recorded Host-close boundaries, then retains the original source header-2 and maintenance
header-3 files with exclusive opens. A recorded issued current-owner lease is checked and
retained separately. It creates one new exclusive recovery file whose header binds a fresh
recovery epoch, both original resources and the selected registry hash. Missing, unknown,
changed or held resources reject; no PID, TTL or file-availability-only takeover is used.
Cleanup closes only its exact handles and preserves all files and persistent registration.

This resource set has no public root/context/use accessors. Dedicated session methods can
publish its fresh epoch/header/input-hash reference and update only recovery state under
the short registry lock. Replacing a prior recovery reference also requires its original
exclusive file and exact header; an uncleared `ioActive` state blocks reacquisition.
An optional namespace-owned artifact identity/path remains a reference, not an access grant.
The codec omits the optional recovery member when absent, preserving existing v3 bytes;
unknown members and incomplete recovery records still reject. Epoch/state metadata does not
grant database access on its own. The accompanying
`RelocationRecoveryLeaseSelectionTests` definitions cover literal metadata/header selection
only; they do not execute filesystem/SID/native code, and have not been run.

`ManagedSpaceRelocationRecoveryFactory(selectedCoordinator, verifier)` now constructs a
private receiver without SID, filesystem or database initialization. Begin requires the
existing selected namespace/journal, original exclusive source and maintenance files,
a new exclusive recovery epoch, and durable recovery registration before any data use.
The receiver rechecks physical roots, all other owned/retired roots, canonical descriptor
hashes, source inventory/main-file identity and required snapshot/target database evidence.
Long inventory and SQLite verification stay outside the registry lock. Database paths are
available only through its private counted `IManagedSpaceRelocationRecoveryData`/use; disposing
that facade joins its work but does not dispose the keeper's underlying physical resources.
SnapshotFixed exposes its real target context while withholding a target database path.
Null or empty migration evidence at SnapshotFixed is unbound: the exact snapshot verifier
supplies the first nonempty known-schema ordered set. Reset binds that real observation too;
an already-recorded nonempty set must match exactly, including order. Blank or duplicate
entries never establish schema evidence.

Implemented source branches are New continuation, Old verified/reviewed transfer, and explicit
Old reopen. Early Old reopen exclusively creates and durably records a namespace-contained
snapshot artifact before asking the database verifier to capture it; partial artifacts are
preserved. Current-owner writers are genuine private leases issued after verified authority;
an issued Host requires its exact close/join or activation callback. Completion closes owned
read resources and the original recovery/maintenance leases under the short publication
boundary before releasing the fence. Persistent ownership, retired roots and all physical
artifacts remain. An uncleared recovery I/O state or unconfirmed Host close blocks takeover.

`ResumeMigrationAsync` now retains a private maintenance child under the same keeper.
SourceDrained creates the genuinely missing target; TargetCreated captures a new owned source
snapshot; both advance to SnapshotFixed before the DB owner rebuilds the one staged database.
An existing partial DB is retained at its exact journaled relative path/length/hash. These
artifacts are re-read before payload comparison and cannot be removed from the journal;
unknown files are never hidden by a filename glob. Incomplete regular copies are continued
only when existing files exactly match the source evidence; partial or changed files reject.
Child use remains counted through copy/rebase/audio. Closing it joins work only: the parent
keeps all original source/maintenance/recovery resources. Child CreateReview synchronizes the
parent's verified/reviewed facts; ownership publication and activation use the same parent.
The recovery consumer must skip old-Host handoff/close and initial snapshot Capture for this
already-prepared child, then run copy/rebase/audio/final observation before a final review.

Unregistered target creation and incomplete snapshot artifacts remain blocked/preserved;
they are not generic existing-root adoption.
`TraceFold.Media.Infrastructure.Tests.Spaces.ManagedSpaceRelocationRecoveryFactoryPureTests` defines
three in-memory cases for inert creation, exact pending-object retention and cancellation
before namespace/native/database entry. That exact class is NotRun; it is not the separate
`TraceFold.Media.Infrastructure.Tests.Spaces.OwnedValidationRecoveryBootstrapPureTests` class,
whose three BCL cases passed signature-subject rejection, pre-cancelled entry and injected
canonical-sandbox/no-context observations. Those three cases are not genuine native factory,
SID, catalog or receiver execution proof.

Separate owned protocol validation passed the nine-case/five-method scope with fresh
SID/Win32/JSON/SQLite roots and twenty exact helper processes. It covered a real forward
OwnershipTransferred checkpoint, fresh-process recovery/data/use/current-owner lease and
the selected exclusion/stale/changed-evidence counterexamples. Its positive case deliberately
did not activate a Host or release the completed-migration fence. Earlier fixture failures
remain separate from that successful run.

One later fresh owned New scene completed the actual App/Host path: the genuine receiver's
target lease reached the target Host and normal window, the existing observer used the real
SavedView VM/service/store chain, the product closed normally, and a separate read-only
process reopened the persisted row and observed completed journal/fence state with zero
writer sessions. Source retention was observed; this does not claim an unchanged whole
source tree. Scope isolation, exact helper/product exits and input/environment restoration
were independently recorded. This is one New-owned validation, not Old/partial recovery,
actual old-Host drain, the full Settings/SavedViews UI matrix, production-data activation,
crash-point exhaustiveness or whole-D2 acceptance.
