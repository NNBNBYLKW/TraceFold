# Managed space creation and initialization

This is an internal source API, not production activation approval. No constructor selects a user profile path,
opens storage or invokes Native identity APIs. The App descriptor contract remains
the only authority for identity/format/layout: `dataRoot/space.json`, five fields,
schema/protocol 1, `managed-v1`, database path `database/space.db`.

## Coordination schema 2: current source checkpoint

`spaces-registry.json` now uses strict coordination schema/protocol 2, separately
from the unchanged descriptor format. It stores `catalogState`, persistent
ownership references and one `writerSessions` array. `LiveClaims` is only an
in-memory compatibility projection of managed sessions, never another JSON
authority. Existing schema-1 namespaces are Unsupported; there is no automatic
upgrade, adoption or replacement of an unknown namespace.

`ILegacyWriterAdmission.BeginLegacyAsync(existingWriteRoots, cancellationToken)`
returns a private session after same-lock physical conflict checks, CreateNew
exclusive lease and atomic registration. Only a genuinely absent namespace can
be initialized as a control plane with `NotInitialized` catalog; this does not
assert historical NeverUsed or grant catalog bootstrap permission. Constructors
remain inert. `BeginLegacyAsync` accepts existing verified roots;
`BeginLegacyCreatingAsync(existingParentDirectory, directoryName, token)` creates
one fresh leaf through durable Creating and proof-bound promotion. Existing
targets, including aliases, are never adopted by that entry.

`ReserveExistingRootsAsync` persists the full used-root union and increments its
revision before returning. `BeginUseAsync` also retains an operation reference;
the caller must hold it through actual I/O, cancellation and cleanup. Physical
disjoint legacy sessions may coexist; independent overlapping roots are refused.
Known descriptor markers at a requested root or its bounded ancestor chain refuse
legacy admission; a missing registry cannot silently adopt that managed boundary.
Raw parent lease availability keeps the record as `CrashedUnconfirmed`, including
for managed writers. No PID/TTL or stale-file observation discards a reservation.

`CompleteDrainAsync` is the trusted owner's explicit attestation that every
host/worker/child/DB/log writer has stopped, and also requires zero outstanding
operation uses. It removes only the exact registered tuple/revision after fresh
root checks. Dispose without successful drain leaves an uncertain reservation;
all owned handles are still attempted on failure. Neither path deletes user data
or managed persistent ownership.

The current private parent also retains library-lifecycle DB and content uses.
Managed `DisposeAsync` and legacy `CompleteDrainAsync` seal new admissions and
asynchronously wait for those exact retained uses outside the parent lock.
Synchronous disposal defers the original claim close while such uses remain.
A failed resource close retains the same resource and reports uncertainty;
neither a timeout nor a zero UI counter releases its claim. The factory's
`RetryUncertainCloseAsync` retries only those retained failed resources.
These parent pins are separate from the
[per-asset/path use gate](../LibraryLifecycle/README.md); they do not establish
that every reader, player, preview or ingest producer is wired. The new genuine
managed/legacy close-and-readmit definitions require their own execution scope.

Fresh managed creation uses two short transactions. The first explicitly
initializes the managed catalog if requested and durably registers Creating with
its exclusive process lease, before any target mkdir/descriptor/role I/O. The
second rechecks the complete private tuple, revision, namespace identity and
current generation; successful atomic `TryCreate`, retained native target/parent
handles and fresh IDs mint the private promotion proof. It replaces the exact
prospective slot and appends ownership in one JSON publication, preserving all
other reservations. A path, public DTO or an observed existing orphan cannot
substitute for that proof. Failure retains the actual reservation/files and
separates `CreatingReservationCommitted` from `RegistrationCommitted` ownership.

Promotion returns an Initializing lease, not Ready. The trusted caller performs
copy/SQLite/content work outside the short lock. Complete rechecks private lease,
physical root, descriptor raw SHA and initialization journal, publishes ready and
Registered state, and revalidates successful retries without another generation
write. Disposal before completion preserves CrashedUnconfirmed plus ownership;
normal completed disposal removes only the process session. Existing Acquire now
also uses the full v2 writer snapshot, so legacy/prospective reservations cannot
be lost through the header1 compatibility projection.

Valid UTF-16 pairs and literal `~` components are representable. Runtime probes
through the unique resolver distinguish actual existing aliases from a freshly
confirmed first-missing component, then re-open the pinned parent. No missing
result invents a target identity or proves a dead volume online. Unresolved
future short-name relationships remain Unknown rather than guessed. A new
contained legacy temp leaf uses its already admitted whole-root scope;
`CreateContainedRootAsync` returns a use that pins the leaf and prevents drain
until disposed. Additional missing parent levels can be created within that
scope; arbitrary existing/new external roots are not implicitly adopted.
Name constraints are checked against the
[Windows file naming rules](https://learn.microsoft.com/en-us/windows/win32/fileio/naming-a-file);
that reference does not substitute for actual resolver identity/alias evidence.

Control-only catalog reads return explicit NotInitialized and never bootstrap;
an initialized catalog with only pending Creating entries reports Incomplete.
Ready-opener/catalog check physical writer-root separation without probing live
lease files, and never grant a writer. General external managed write roots are
still rejected; only the private purpose-bound work-root API below can add its
fresh operation slot. Program/App/settings/DI/Backup consumer admission
is not connected by this source checkpoint. Its new source/test definitions have
not been compiled or executed; previous checkpoint results apply only to their
original byte bindings, not this code or production activation.

## Managed work roots and consumer handoff

The genuine live `IRootClaimLease` also implements App `IManagedSpaceOperations`.
Use that **same instance**: `operations = lease as IManagedSpaceOperations`; there
is no path/context-only factory or separate coordinator wrapper. Its single
`CreateOwnedWorkRootAsync(ManagedWorkRootPurpose, CancellationToken)` entry takes
no caller-chosen parent, name or existing directory. It refuses an initializer
before completion and ended/uncertain owners.

`RestoreStaging` chooses the current dataRoot's physical parent and creates a
fresh `.tracefold-restore-<operationIdN>` sibling. `TemporaryWork` chooses the
fixed, physically contained `work` role and a fresh `.tracefold-work-<idN>` leaf.
The server mints the ID. Every role/name/direct-parent relationship is rechecked
by the one resolver. A short transaction first extends the existing session's
union with a purpose/nonce-bound prospective slot; successful exclusive mkdir,
retained physical proof and fresh global checks then atomically promote only
that slot. Ownership/descriptor stay unchanged. Unknown or forged role/name/
nonce, other Space overlap, existing target or stale session fails closed.

The returned `IManagedSpaceOperation` is an opaque counted use. Keep it alive
across Stage/review/Apply/cancellation and owned-content cleanup. Actual staging
belongs in a child such as `operation.Root.CanonicalPath/contents`; cleanup may
remove that child, while the outer admission directory remains pinned. Dispose
ends the use, but its root stays in the process session's used union until the
parent writer drains. The outer leaf is retained, never recursively swept by
admission. Parent disposal with active uses, or ambiguous committed creation
failure, keeps an uncertain reservation instead of quietly freeing roots.

Registry root references serialize `purpose` and nullable `operationId`; only
the exact known older schema2 root shape reads as General/no-operation. Unknown
fields/roles are rejected, and schema1 is still Unsupported. Header1 remains
single General existing dataRoot only. Public role DTOs are pure evidence, not a
way to mint a private operation. Native refresh validates purpose geometry; the
pure model keeps purpose/nonce in union equality and excludes all other roots.

Consumer owners: lifecycle retains the primary lease through Host shutdown;
DI registers its existing operations interface instance. D1 uses the returned
work root as the parent for its owned staging child and retains the operation
in its review/apply state; it must remove the old uncontrolled sibling mkdir
path. These Program/App/Settings/DI/Backup changes remain with their respective
owners and are not implemented here. This managed interface never invents a
legacy SpaceId or silently adopts its working directory.

## Legacy startup and equivalent operation capabilities

`BeginLegacyStartupAsync(requestedDataRoot, token)` is the actual backend startup
entry. It returns the SAME admitted `ILegacyStartupSession` plus complete
canonical `StartupPaths`. Lifecycle must call it after primary routing but before
prefs/log/Host/DB target I/O, then pass these exact paths to all consumers. Do not
replace only RootDirectory while retaining drive-letter DB/log/prefs paths. The
existing `LocalAppDataPathProvider` is reused with the explicit canonical root;
there is no second layout authority or implicit profile/environment fallback.

Only the unique resolver's initial not-found result can drive the bounded
nearest-existing-ancestor walk. The backend, not Program's Directory.Exists
loop, creates missing levels inside a durably admitted scope, pins real created
identities and admits actual existing role aliases before returning paths. It
does not open, migrate or create the legacy DB, or load prefs/Host. A DB reparse
entry is rejected. Ancestor/identity/permission uncertainty remains a failure.

This reuses the EXISTING `EnsureAdmissionSession` bootstrap path: genuinely
missing namespace -> atomically owned strict control plane with NotInitialized
catalog. An AlreadyExists race must re-read a complete known strict envelope;
it never adopts an empty/partial/unknown namespace. Corrupt/old schema/unknown
identity is not rebuilt or migrated. Ordinary first legacy startup needs no
prior managed-space creation or manual JSON editing. Failure abandons the actual
partial session conservatively; it never returns a usable startup lease.

The actual `ILegacyWriterSession` implements `ILegacySpaceOperations` with
`CreateOwnedWorkRootAsync(LegacyWorkRootPurpose, token)` and
`CreateOwnedBackupRootAsync(existingDestinationParent, token)`. Its primary
General root is the canonical dataRoot; earlier used ancestor/configured roots
remain in its monotonic union. Restore staging, default/admitted work and
external backup outputs use this same live tuple/epoch/lease, not a fake SpaceId
or another DI owner. A legacy source is never passed through a managed DTO.

Both managed and legacy `CreateOwnedBackupRootAsync` accept a selected EXISTING
parent only, then mint a fresh `.tracefold-backup-<idN>` child container using
durable reservation and real owned-create proof. The parent is NOT adopted as
an owned work root. Its canonical physical origin is retained/revalidated in the
root metadata. D1 must put both its partial backup directory and final publish
directory beneath the returned container, so Directory.Move stays within that
admitted scope; the actual final result path is returned to the UI. Output
inside source/another owned Space, unknown origin or existing target is refused.
The original two work purposes alone do not cover an arbitrary external backup
destination. No `OpenOwnedWorkRootAsync` or path-only capability is introduced.

## Explicit failure facts for owning boundaries

Consumers use `SpacesFailureFacts.TryRead(exception, out facts)`, never Message
parsing, arbitrary Aggregate flattening or inner-first inference. Known wrappers
implement `ISpacesFailureFacts`; an owner can also attach facts to the SAME
single exception before ExceptionDispatchInfo rethrow, preserving its type,
stack and OCE token. These are diagnostic data, never storage/admission authority.

Facts expose original `PrimaryFailure`, a copied read-only `CleanupFailures`,
`PrimaryAttributionKnown`, explicit `BoundaryPhase`/`PrimaryPhase`, and nullable
stable-code tokens. `SpacesFailureAggregateException` preserves mixed/only-
cleanup roles without rebuilding the original exceptions. Primary-only remains
the original exception. An opaque Aggregate keeps unknown primary attribution,
phase and code even when its surrounding boundary phase is known. No path-like
raw text becomes a stable code. Known nested facts remain nested, not flattened.

`LegacyStartupException`, `LegacyWriterCreationException` and
`ManagedWorkRootCreationException` carry the facts plus their prior stage,
commit/origin/root references. Some original exception facts self-reference:
when PrimaryFailure is ReferenceEquals to the exception being read, display it
once rather than recursively reading it again. Unknown inner attribution stays
Unknown. Producer definitions cover mixed primary+cleanup, only-cleanup,
unknown Aggregate and cancellation identity; no runtime success is claimed by
the presence of this contract. Desktop formatting and DI/D1 ticket consumption
belong to their respective owners.

Each facts node is one actual producer boundary: PrimaryFailure stays that
boundary's ORIGINAL object (possibly another known wrapper); CleanupFailures
contains ONLY its locally caught cleanup. A nested P/C1 wrapper plus new C2 is
kept as outer(wrapper,[C2]) -> inner(P,[C1]), never flattened/replaced by P.
Consumers traverse only explicit TryRead links with reference-visited/self guards
to show P/C1/C2 and their known phases/codes. An inner only-cleanup wrapper does
not become a primary; an owned release-facts entry caught during outer cleanup
keeps its inner phase/code/topology. Unknown primary phase is never defaulted to
the outer boundary phase. Arbitrary Aggregate inners remain opaque.

`JsonRootClaimCoordinator` implements App `IManagedSpaceCreator`,
`IRootClaimCoordinator`, and `IManagedSpaceRenamer`. The creator methods take a
`SpaceDescriptor`, explicit
existing parent directory, new single directory name, `RootWriterBoundary`, and
cancellation token; they return `ValueTask<IRootClaimLease>`.
The input descriptor is a format/display-name **template**. The creator generates
the fresh target SpaceId under its namespace transaction; the returned
`lease.Context` is the actual target descriptor, root and identity. Never assume
the template ID is the target ID. Source descriptor/raw bytes/old ID are provenance
owned by the restore preparer, not a target descriptor to copy over the new root.

The only production service entry is
`CurrentUserSpaceServicesFactory.CreateProduction() -> JsonRootClaimCoordinator`.
Its fixed namespace is
`Path.Combine(LocalApplicationData, "TraceFold.SpaceRegistry")`, independent of
dataRoot, legacy data-root overrides, installation and protocol/app version. The
single leaf's parent is existing LocalApplicationData. The explicit factory call
only reads that absolute folder value/current Windows SID and creates one fresh
process epoch, resolver and coordinator; it does not inspect/create namespace or
data directories, bootstrap, clear claims, open a DB or Host. Reuse that same
returned instance as opener/claim/creator. No production namespace override or
fallback to cwd is exposed; unavailable scope is typed failure.

## Read-only registered catalog

The same coordinator also implements App
`IManagedSpaceCatalog.ReadCatalogAsync(CancellationToken) -> ValueTask<SpaceCatalogSnapshot>`.
It captures a consistent existing registration document under the short lock,
then observes only the bounded registered paths outside that lock (codec limit
1024 entries/1 MiB). Physical identity/ancestry, namespace overlap, the unique
descriptor codec/raw hash and initialization readiness are checked per entry.
Display names are exposed only after physical/descriptor bindings verify; names
may duplicate and SpaceId remains the identity. One unavailable/unknown root does
not discard other healthy entries. No private descriptor/content is copied to the
registry or added to catalog results beyond the verified name/root references.

Namespace state distinguishes Healthy, Missing, Incomplete, Corrupt, Unsupported,
Unknown and Changed. Missing is an observed lookup failure, not proof that the
namespace was never initialized or may be recreated. Empty Healthy is returned
only for an actual healthy empty snapshot; unknown/corrupt/unsupported state is
never defaulted to an empty ready list. A final namespace identity/generation/raw
hash recheck detects observed changes; rows are retained but all entry states are
downgraded to Unknown on change or inability to reconfirm. Individual descriptor
double-read inconsistencies are likewise Unknown.

Catalog is a bounded observation, not a lasting physical proof or lease/free/
running query. It never probes/prunes live lease files, bootstraps, repairs,
enumerates the disk, writes generation/claims/journals/descriptors, opens a DB or
starts a Host. Selection still uses registered ready-opener and primary Acquire
for fresh validation. Constructors are inert, cancellation is checked before and
after namespace reads and between entries; no long initialization is run here.

## Managed-space display-name rename

`IManagedSpaceRenamer` operates from one active managed Host on a different,
closed, Ready registration. Preview holds the existing namespace lock only for
the short registry/identity comparison and database exclusive-open guard; it
does not await or start a Host. A target writer registration, active relocation,
root-identity mismatch, descriptor/journal instability, empty database, or
non-canonical new descriptor fails before an intent is written.

The durable intent is published from a same-directory unique `.pending` file
using create-new plus flush/close and a non-overwriting final move. It records
the exact old/new descriptor and ready-journal bytes plus the initiating/target
SpaceIds, root identity, registry base generation/raw hash and operation ID.
Publication advances `space.json`, `space.initialization`, then only the exact
target ownership digest in the registry. Other ownerships, live claims, writers,
and v3 relocation/retired state are retained. All three final bytes are read
back before success.

Recovery accepts only the initiating managed SpaceId and a request bound to the
final intent raw SHA-256, operation ID, target, root, old/new digests, and the
registry generation/raw SHA-256 observed by that recovery preview.
`RecoverAsync` rechecks the registry binding inside the same registry session,
before publishing any target file; a stale binding fails with
`space.rename.recovery_preview_stale` without writes. A fresh preview acquires
the latest binding and can preserve unrelated registrations committed during the
interruption. A consumed or otherwise stale request cannot be replayed.
`ManagedSpaceRenameIntent` re-derives the new ready journal from the old ready
claim/epoch and rejects identity changes. `Prepared` advances only through the
ordered partial states; `Completed` is cleanup-only when all three files are new.
All-old or mixed states under a Completed intent are conflicts, never replay
authority. Catalog marks every pending rename non-Ready while retaining its exact
SpaceId and recovery facts.

Temporary orphan intent files are ignored. While a recoverable partial rename
exists, unrelated spaces can still acquire a managed writer and their new
writer sessions survive recovery, but an attempt to acquire the target itself
fails with `space.rename.recovery_required`.

- `BootstrapAndCreateManagedAsync` explicitly initializes the catalog and creates
  its first space. A healthy existing control plane with NotInitialized catalog
  is eligible and its legacy reservations remain in the conflict snapshot.
  Already initialized, unknown or schema1 namespaces are refused. Absence alone
  is not proof of never-used history; this entry is not recovery.
- `CreateManagedAsync` appends only a newly owned root to an existing healthy
  namespace. Missing/corrupt/unknown registry, reused ID, existing target,
  overlapping physical ownership or unknown identity fails closed.
- `CompleteInitializationAsync(IRootClaimLease, CancellationToken)` accepts only
  this coordinator instance's exact, still-live initializer lease. A fake or
  disposed lease cannot mark a real space ready. Exact successful-lease retries
  are idempotent. The trusted caller validates SQLite/content before completion;
  this ownership layer does not implement those validators.

The restore boundary uses this same interface once: prepare source staging
independently, request a fresh target, retain the returned initializer lease while
materializing/rebinding/validating into `lease.Context`, then pass that exact lease
back to Complete. The coordinator retains target/ancestor/namespace physical
handles and the process lease throughout. An arbitrary prepared-directory path
or a separately constructed lease is not a creation proof and is never adopted.

## Commit points

| Phase | Durable facts and failure behavior |
|---|---|
| Namespace | Only an exclusive successful leaf mkdir permits initialization. New lock and registry use CreateNew, flush and same-directory no-overwrite publication. Existing damaged/unknown state is never repaired by creation. |
| Owned root | Successful exclusive leaf mkdir is followed by real physical identity resolution. Only this newly owned root receives the seven fixed managed directories, `space.initialization` and `space.json`. A journal begins `incomplete`. |
| Registration | Under the same short FileShare.None registry lock, all known roots/descriptors/ancestors and live claims are checked, an exclusive process lease is created, and atomic JSON replacement appends exactly one persistent ownership and live claim with generation+1. This commits registration, not readiness. |
| Initialization | The returned initializer holds the process lease while the caller copies/rebases/validates data or initializes SQLite outside the registry lock. Incomplete state blocks ordinary Acquire even after release/crash. |
| Ready | Completion rechecks live reference/epoch, namespace, physical root, descriptor raw hash and journal under the short lock, then flushes and atomically replaces the journal with `ready`. No long copy/SQLite work occurs under the lock. |

`space.initialization` is a bounded private initialization journal containing
state and identity/hash/creator-reference bindings, not a second descriptor. It
does not contain descriptor display name/layout or database content. Its header
is `tracefold-space-initialization:1`; unknown/corrupt/missing/conflicting journals
throw `SpaceInitializationException`. Earlier manually registered roots without
a journal require separate verified initialization/recovery; missing state is
never silently upgraded to ready.

`ManagedSpaceCreationException.RegistrationCommitted` is nullable: `true` means
new canonical registry bytes were observed, `false` means old canonical bytes or
an exact pre-commit failure, and `null` means Missing/Unknown catalog state.
`Stage`, `InnerException` and copied
`KnownOwnedPaths` preserve failure/partial-materialization facts. Paths list
confirmed creations, including pending names later moved; it is not a recursive
cleanup authorization or proof that every path still exists. This slice retains
partial files/directories instead of sweeping/deleting unknown objects. Once
ownership commits, it is not rolled back into an adoptable foreign root. Normal
lease disposal removes only the exact live claim, closes owned handles, and keeps
persistent ownership and incomplete state. Recovery, transfer, removal and
automatic pending-file maintenance are not implemented.

ReplaceFile failure is not proof that the old target survived. Registry and
ready-journal publication retain a flushed, independently created old snapshot
and request a distinct backup. On exception, `SpaceMetadataPublicationException`
records actual canonical/pending/old-snapshot/backup existence and hashes plus
OldCurrent/NewCurrent/Missing/Unknown before/after recovery. Only Missing with an
exact verified owned old snapshot permits same-directory no-overwrite recovery;
an unknown or newly current target is never overwritten. All versions remain
for diagnostics, no empty registry fallback is used, and no failure is promoted
to success. An Acquire failure may have published a now-stale live reference;
a Release failure may already have removed it. Callers inspect publication facts
rather than assuming an exception means no commit. A readiness publication can
similarly be old/incomplete, new/ready, missing or unknown. Production callers hold
their directory guard and short lock; fault-adapter tests are owned filesystem
simulations, not reproductions or acceptance of real Win32 1176/1177 failures.

Acquire does not hand a new lease to its caller until all stale/transient/session
resources have been disposed successfully. Disposal attempts are collected one
resource at a time; a throwing adapter cannot skip later owned cleanup or mask
the body/publication exception. On cleanup failure the not-yet-returned lease
file and retained identity guards are also closed, without deleting ownership or
unknown objects. A published live reference may therefore remain as an exactly
observable released-parent reference, not proof of child-writer quiescence.
It is not automatically reclaimed. Creation, Release and initialization completion use the
same primary-error-preserving cleanup discipline; aggregates retain the original
publication facts as an inner exception. A cleanup failure never turns a failed
handoff into a successful lease grant.

All cooperating versions must inject the same stable physical current-user
namespace, independent of protocol version. Actual operations check the current
Windows SID. Existing local NTFS/ReFS identity is resolved only by the shared
`Win32RootIdentityResolver`; directory handles protect identity/rename, while
separate exclusive lease files provide cooperative writer exclusion. No PID/TTL
takeover, Windows OS registry, process spawning or named mutex across await is
used. Fixed writable roots must remain contained. This cannot block arbitrary
same-user writes by old binaries ignoring the protocol, or replace descendant
reparse/hardlink checks in consumers.

Opening `spaces-registry.lock` uses one bounded retry loop only when Windows
reports sharing/lock violation errors 32 or 33. The namespace identity guard is
acquired before that wait and retained by the resulting session. Other I/O,
missing-file, access, descriptor, database and lease failures are not retried;
an operator-held control lock still fails with the original `IOException` after
the bounded window, and cancellation stops the wait.

Creation tests are split into pure pre-I/O definitions and explicitly labelled
`OwnedFilesystemAndNative` definitions. The latter require separately authorized
Windows execution and an explicit existing dedicated
`TRACEFOLD_SPACES_FIXTURE_ROOT`; there is no fallback temp/profile path. Fixtures
retain their unique artifacts. Source definitions and static inspection do not
prove actual Native/atomic-write/concurrency/crash safety or complete W1.

## Restricted owned-validation entry (source only)

`OwnedValidationSpaceServicesFactory.CreateExplicitAsync(encodedMarker, token,
cancellationToken)` returns an `OwnedValidationLaunchEnvironment` only after
strict marker/HMAC validation, current-SID equality, and real sandbox identity
and ancestry verification. The sandbox must be a strict physical descendant of
this workspace's existing `.cache/tmp`. The production factory is unchanged.
The factory does not read marker/token environment overrides or create roots.

Marker transport is schema 1, canonical UTF-8 JSON encoded as unpadded
base64url. `proof` is the final field and is HMAC-SHA256 over the exact unsigned
canonical bytes; token and proof each decode to 32 bytes. Namespace is one safe
leaf, never an independent absolute-path setting. Unknown/duplicate fields,
noncanonical encodings, mode/SpaceId conflicts and mismatches fail closed.

The returned coordinator and `IdentityProbe` share the retained physical sandbox
guard. Existing aliases outside it are rejected by physical ancestry, regardless
of path prefix. Missing targets require a verified in-sandbox existing ancestor;
an Unknown lookup never becomes NotFound. Legacy uses the factory's `legacy`
child path; Managed must resolve a real ready registration by SpaceId. These are
scope checks, not writer leases or cross-namespace writer exclusion.

The caller must retain the environment until all session/ticket writers drain,
then dispose it on every exit, including redirect and failed startup. Disposal
closes handles and does not delete roots, metadata or fixtures. Program routing,
scoped instance keys and child propagation require the Desktop owner's separate
integration; D1 must receive the same restricted probe. Separate bounded owned
New-recovery validation exercised its factory/guard path; that scope is described
in [the relocation protocol](README.relocation.md). Compilation in an unrelated batch does not
validate those effects. The pure guard test definitions inject memory-only
snapshots/handles; they do not establish actual Native confinement.

`environment.CreateManagedChildMarkerAsync(targetSpaceId, token,
cancellationToken)` verifies the supplied token against the original signed
marker, resolves a real ready target through that same coordinator/guard, and
re-signs only Mode/ManagedSpaceId. Scope, sandbox identity, namespace and SID stay
unchanged. The environment keeps signed public transport, never the secret.
A legacy marker cannot be reused for a managed child by adding a production
managed-ID switch. Child routing and token propagation remain the Desktop
owner's integration. These APIs do not authorize production namespace access,
process launch or GUI execution.

## First managed catalog in an existing legacy control plane

`NotInitialized` is distinct from Missing, Unknown and Healthy: a healthy known
coordination envelope can already contain live Legacy sessions and roots while
its managed catalog has not been initialized. Catalog load/refresh remains
read-only. First managed creation requires the user's explicit
`BootstrapNewNamespace` intent and confirmation; it must not be inferred from a
refresh or presented as an already initialized catalog.

`BootstrapAndCreateManagedAsync` reuses `EnsureAdmissionSession`. An existing
healthy envelope is strictly reopened, not deleted/rebuilt; initialization
requires its catalog to be NotInitialized. Creation preserves its namespace
identity, ownerships and observed Legacy sessions/roots/claims while adding the
new creating registration. Already-initialized/creating, corrupt, incomplete or
unsupported state is not reset to an empty namespace. Confirmation does not
override physical identity or writer-conflict checks.

## Library incoming roots (source-only extension)

The genuine managed/legacy operation owner implements
`CreateOwnedLibraryIncomingRootAsync(existingLibraryRoot, cancellationToken)`.
The string only locates a candidate: managed verifies the exact physical
`dataRoot/library` role; legacy requires the same private session to have bound
its current Library role through `ICurrentLibraryRootRoleBinder`. The settings
consumer invokes that binder only after loading or successfully persisting its
settings. Binding reuses global exact/ancestor/alias admission and preserves the
used-root union. No database is read by the Spaces binder.

Legacy role identity and its monotonic epoch are private to the live session.
Changing the physical Library, including changing back later, invalidates old
incoming getters. No role is reconstructed from a caller DTO or after a crash.
Retained registry references still block conflicts until actual session drain;
normal operation disposal does not shrink the parent's used-root union.

The server mints an independent OperationId and a fresh restricted child named
`.tracefold-incoming-<operationId:N>` under that exact admitted Library root.
`ManagedLibraryIncoming`/`LegacyLibraryIncoming` are distinct purposes. The
existing short registry-lock reservation precedes directory creation, and the
existing private creation proof/atomic promotion supplies the actual root.
There is no arbitrary existing-root adoption, Backup-purpose substitution, or
relaxation of another owner's disjointness/unknown-identity checks. Library
volume roots follow the same child rule; namespace overlap or another writer's
conflicting footprint remains a typed denial.

An incoming operation's live Root getter rechecks the original private owner,
lease/epoch, registered operation/root/origin identity and physical parent.
Copy/verify/publication stays outside the short registry lock. The operation
must survive until copy, validation, same-volume rename and exact-child cleanup
finish before parent drain. The empty outer container is retained. Incoming is
staging, not a formal Library asset or D1-originals source; those consumers must
use the actual purpose/claim/proof and must not infer ownership from a prefix.

The new `LibraryIncomingOwnedTests` are unexecuted definitions covering actual
private binding, wrong/unbound role, promotion, epoch invalidation, parent
disposal and managed ownership retention; their managed case includes SQLite
initialization. They require separate owned Native/SQLite execution authority.
The explicit-folder integration is one Theory with two same-volume rows. A
supplied import-page sequence selects initial Source display; the default-null
entry selects initial Natural display. Both preserve the immutable ordinal
source baseline, hashes, page IDs and original times, and check persisted intent,
mode-switch CAS/progress, reopen, availability and normal drain. Repeated
Manual/Automatic scans exercise the existing top-directory-only scanner, not a
new recursive exclusion mechanism. This is not cross-volume, GUI, crash-safety
or complete W1 acceptance.

The explicit owned-recovery routing entry is
`OwnedValidationSpaceServicesFactory.CreateExplicitForRecoveryAsync(encodedMarker, token, cancellationToken)`.
It requires the signed Managed mode and assigned space ID, then performs the same current-SID,
workspace-cache sandbox identity/ancestry and namespace checks as the ordinary owned factory.
It does not resolve an ordinary ready space, acquire a writer or create a managed context.
Its environment has `IsRecoveryBootstrap == true`, a `VerifiedSandboxRoot` taken from the
factory-retained canonical physical snapshot, and a null `VerifiedManagedContext`.
The sandbox path is an observation for controlled bootstrap routing, not space-write authority.
Recovery still requires the same coordinator's genuine journal/lease admission; ordinary
`CreateExplicitAsync` keeps its ready-context behavior and `IsRecoveryBootstrap == false`.
Neither route falls back to production paths or initializes missing/corrupt registry metadata.
The internal `VerifyKnownReadOnlyScope(encodedMarker, token, cancellationToken)`
entry instead requires an existing exact namespace. It reuses signed marker,
current-SID, workspace-cache ancestry and physical sandbox/namespace checks,
and retains the actual guard and namespace handle. Its disposable result exposes
only marker data, physical snapshots, fixed registry locator and identity lookup
interfaces; it constructs no coordinator, ready context, registry session or
writer. Consumers must still validate the bounded registry/descriptor bytes,
known receipt bindings and actual file handles. These observations do not form
a multi-file transaction or authorize writes. Close starts by rejecting new
lookups, and an unknown close retains the same owned handle chain for retry.
`TraceFold.Media.Infrastructure.Tests.Spaces.OwnedValidationRecoveryBootstrapPureTests`
passed exactly three BCL cases: early signature-subject rejection, pre-cancelled entry and
retained-canonical-vs-marker/no-context observations. The different exact class
`TraceFold.Media.Infrastructure.Tests.Spaces.ManagedSpaceRelocationRecoveryFactoryPureTests`
is NotRun. The bootstrap BCL result is separate from the later single fresh owned New
App/Host validation in [the relocation protocol](README.relocation.md); it is not itself
native/SID/catalog/receiver or Host proof and does not establish Old/partial or complete W1/D2 acceptance.

The internal `RetainSoftwarePublicationUse(actualManagedLease, cancellationToken)`
entry mints a distinct software use from this coordinator's private ready managed
parent. It checks the exact claim/epoch, descriptor and fixed physical `software`
role without adding a persisted purpose, writer, namespace or registry generation.
It shares only the parent's retained-resource close barrier, not Audio or Library
authority. `CreateFreshContainer` exclusively creates
`software/.tracefold-software-publication-<PublicationId:N>`; the returned target
names its initially absent `payload` child, never the already-created outer root.
Existing targets are refused, and no existing orphan is adopted or deleted.
The producer can attach its actual owned IO/DB/cleanup chain; disposal seals new
calls, binds one actual close/join task under the use gate, releases that gate,
then awaits the real chain, closes retained guards and only then releases the parent
pin. Failed closure keeps the same objects, including failed capture cleanup,
for `RetryUncertainSoftwarePublicationClosesAsync` on that actual parent.
Concurrent `DisposeAsync` calls join that same task, including its original
failure. A separate `RetryCloseAsync` starts an explicit later attempt; it does
not turn repeated Dispose success into an acknowledgement. Closing the staged
producer while holding the publication gate is forbidden, because its operation
borrow may already hold the stage gate while entering this use. The caller must
also dispose the publication use outside its own staging-borrow callback.
The borrowed managed parent is not part of that owned chain and cannot be bound
as a resource to close; the Host retains and drains that parent separately.
After any failed close, a later no-op/successful repeated Dispose is insufficient:
the same owner must provide `ISoftwarePublicationCloseAcknowledgement` based on
actual child/handle closure and cleanup. Without that acknowledgement the slot
and parent pin remain Unknown. A declared acknowledgement is also checked after
a first successful disposal; task completion alone cannot override a false ack.
The first failure references remain in `CloseFailureHistory`. Native identity
handles without an auditable acknowledgement cannot clear a failed close by retry.
Fresh role/source validation also transfers any guard or registry-session object
whose close fails into this same use's retained Unknown chain before throwing.
The actual object and first exception stay reachable; subsequent successful
closure of unrelated guards cannot release that validation failure's parent pin.

`RunVerifiedPublicationAsync` accepts only the same private parent's actual live
TemporaryWork operation. It freshly validates its registry entry and physical
work root, the fixed source `payload`, its expected ID, volume and fresh target
container. The Software producer must hold its staging close gate while lending
that operation. Its callback performs the same-volume non-replacing move to the
initially absent target `payload` child; no arbitrary final path is accepted.
The callback window has an explicit live check and expires when the callback
finishes. No registry or parent lock spans callback awaits. Afterward the use
checks the same payload ID at the target and absence at the original source;
successful return is physical move verification, not a business/DB commit.
Business publishers use `RunVerifiedPublicationAndCommitAsync`: its move callback
returns before the use runs all physical postchecks. Only afterward does it set
`window.VerifiedPayload` from the actual target snapshot and managed relative
payload path, switch the window's live check to the moved state, and invoke
`commitAfterVerified` under the same publication window. The older single-callback
method remains compatible for move-only callers; it must not commit database
success from inside its move callback. A commit exception/unknown outcome does not
trigger an automatic rollback or another move. Reservation/target acknowledgement
must already be durable before the consumer moves any bytes.
The actual Software publisher must close or transfer its rename-blocking payload
guards before the move, keep the source operation live until the window returns,
record its ownership disposition, and retain this publication use through actual
IO/DB/known-child cleanup. Callback/task completion does not replace that chain.
No package registration, source deletion or automatic unknown-tree cleanup occurs
in Spaces. Ledger/reservation and business recovery remain Software consumers.

P4's distinct `CurrentHostInteropReadUseFactory` receives only the selected
coordinator, actual managed parent and same-Host `AppDataPaths`. Construction is
inert and `AcquireAsync(cancellationToken)` accepts no caller space/path/marker.
Legacy/unavailable parents fail before native lookup. It retains that private
parent's real close barrier, freshly checks root/descriptor/ready/claim and the
fixed database role, and opens only the existing `database/space.db` with
`FileMode.Open`, `FileAccess.Read`, `FileShare.ReadWrite`. Same-handle regular-file,
canonical-path and physical-file identity checks bind the DB pin; no EF,
DbContext, SQLite connection/query, WorkRoot, new database or writer is created.
The private binding observations are not wire data or another grant.
`EnsureActive` repeats actual root/descriptor/claim checks against the same held
DB handle. `DisposeAsync` joins one close task, sets `CloseConfirmed` only after
all actual handles close, then releases the parent pin. Unknown native closure
retains original objects/facts and never becomes confirmed from a repeated no-op.
The real same-Host search/provider composition, actual Host-started/adopted flag
and session ordering remain the Desktop owner/consumer's responsibility: keep
the use until actual search and its resource closure finish, compare its binding
with the original private grant, and do not mark EndSession after unknown close.

The distinct internal `RetainSoftwareLaunchUse(actualManagedLease, token)` creates
a genuine long-lived launch use from this coordinator's private managed parent.
It rechecks the ready General claim, epoch, descriptor and fixed physical
`software` role. It neither creates another writer nor borrows publication,
Audio or Interop authority. Attach a resources-only `ISoftwareLaunchOwnedResources`
child before business IO. That child must not contain the use/session/borrowed
parent or an outer chain that closes them.
`VerifyTargetAsync` accepts only Software-root-relative payload and payload-local
exe/workdir observations. It retains real payload/parent/workdir guards and a
read-only non-write/non-delete-shared executable stream, verifies native IDs,
length and SHA, and preserves raw relative path spelling. The resulting absolute
paths/IDs are observations tied to the held use, not saved launch permission.
An existing use cannot be retargeted to a different executable observation.
The actual producer must still call its live check immediately before OS use.

Startup admission ends at durable Starting plus completed OS-attempt/observer
registration; it is not this use's full lifetime. The actual native owner keeps
the launch use through confirmed whole-tree exit or definite no-process creation.
Disposal will not close observation handles while the resources child reports
unresolved lifetime. Even after lifetime resolves, all actual child IO/handles
and cleanup must acknowledge closed before native pins and the parent are
released. A failed resource close needs its independent closed acknowledgement;
repeated Dispose/no-op, cancellation, PID availability and CloseHandle alone
are not that acknowledgement. Native guard closure Unknown remains retained,
not retried into success. No Process/Job/launcher registration or executable
execution occurs in this source component; such consumer/runtime effects are
separate Main scopes.
