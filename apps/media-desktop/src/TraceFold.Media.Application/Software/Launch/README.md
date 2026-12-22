# Software launch planning and producer

This folder contains the read-only launch-planning contracts and the
application-level producer/native orchestration seams for a future trusted launch
path. The planner and DTOs have no process, filesystem or root effect.
`SoftwareLaunchProducer` can cross the Native boundary when a caller supplies
the verified infrastructure capabilities. It is not registered as a standalone
production launcher; the managed infrastructure path wires it only behind the
narrow `ISoftwareLaunchService`. The current selected App/fake scope is four complete classes:
ProducerTests `36`, LedgerStateMachineTests `48`, SoftwareLaunchServiceTests `18`
and SoftwareLaunchRunOwnerTests `16`, for `118` definition cases / `110` methods.
The current App observation/holder point passed `118/118` in fresh04, with `0`
skipped. That observation run executed `0` query rows. Its `192009`-byte TRX
(`A82FFD40...`) is bound to the current source/input point. The bound production
Service is `18012` bytes / `A0B56109...`; the current ServiceTests definition is
`60439` bytes / `190FAC7E...`. The run includes the App service observation,
Close and owner-lifecycle cases: the two late E1/Unknown counterexamples pass,
and the bad-binding cases check exact multi-phase ownership with
`NoNativeWaitDispose0`. Arbitrary
bad-binding recovery remains `KnownOpen`.
The prior `111/111` Passed, `103` method checkpoint and the prior production-library
build (`3409408` bytes / `4E924DD9...`) remain distinct records bound to their older
source/test point; the earlier `84/76` result remains the pre-facade checkpoint.

The independent Desktop02 run passes the Desktop shutdown test class
`6/6` in a targeted development slice. Its test project sets
`WindowsAppSDKBootstrapAutoInitializeOptions_None=true` so the existing
bootstrap selects `None` and cannot show an automatic UI prompt; this
does not disable the framework bootstrap and is not Host, product UI or real launch
verification.

Fresh04 is not query-test acceptance; the separate ChoiceReader run is recorded
below. Neither result establishes actual DI resolution, managed lease/Root, Host,
Native process, SQL/software data or product UI behavior. The earlier Producer
post-run readback
remains `NotRun`/`Skipped`; it is not Passed and is not backfilled. These definitions are
not complete S1, scenario acceptance, or release acceptance, and passing cases do not
prove every future error path or invalid-adoption recovery API.

- `ISoftwareLaunchCatalogReader` returns the current committed software catalog snapshot.
- `SoftwareLaunchPlanner` validates that snapshot and an explicit launch ordinal.
- `SoftwareLaunchPlan` contains only Software-root-relative paths, the selected
  executable length/SHA, metadata/lifecycle versions, immutable arguments, and the
  complete manifest used for validation.

The plan does not prove that a file is executable, does not grant access to a filesystem
root, and does not start a process. The caller must provide a current active catalog
snapshot and matching identity/version expectations. PackageId and MediaAssetId must be
the same stable asset identity, and the payload path must contain the snapshot's exact
PublicationId. Empty working directories mean the payload root; all other working
directories must exist in the manifest.

The manifest preserves raw relative path spelling. NFC normalization is used only for
collision rejection and never replaces a public path.

## Launch choices query

`ISoftwareLaunchChoiceReader.ReadAsync(assetId, expectedMetadataVersion,
expectedLifecycleVersion, ct)` is a read-only display projection over the same
catalog entered by launch planning. It performs one catalog read with the same
asset identity for package and media asset. Each ordinal is passed through the
existing `SoftwareLaunchPlanner` validation rather than a parallel path/argv
rule set. Negative, duplicate or non-contiguous ordinals, malformed manifests
and invalid executable/working-directory entries therefore remain typed
`InvalidManifest` or existing launch errors; the reader does not sort or renumber.

`SoftwareLaunchChoices` returns only the asset identity, frozen metadata and
lifecycle versions, and read-only `SoftwareLaunchChoice(Ordinal, SafeLabel)`
entries. It never returns absolute or relative target paths, arguments, working
directories, leases, roots, snapshots or hashes. A zero-entry valid snapshot
returns an empty list after the same catalog/manifest checks; no first item is
selected and no process is started.

`SafeLabel` is display data derived only from an already validated executable
basename. Unsupported invisible Unicode categories are removed and the label is
bounded, but labels are not launch identity and can collide when different
entries share a basename while differing in arguments. Callers must use
`Ordinal`, never parse the label, and launch later re-validates the frozen
versions plus that explicit ordinal. `NotFound`, inactive, stale-version and
manifest errors retain their existing typed launch codes.

The managed infrastructure path registers this reader beside the catalog only
when the live lease is an `IManagedSpaceOperations`; construction and DI
resolution are inert. The current Infrastructure DI point remains outside this
App query run: it was neither production-compiled nor resolved here.
Legacy/default paths register no launch surface.

The ChoiceReader fake tests (`22` cases / `12` methods) passed `22/22` in the
independent Query01 App development run, with `0` skipped and no other outcomes.
Its `37714`-byte TRX (`C620C9F7...`) is bound to the current App source/input
point: contracts `793` bytes / `8D553FD5...`, reader `3608` bytes /
`4F3EB258...`, tests `17346` bytes / `CA9FD81E...`. It exercises the read-only
Reader with the existing Planner and an
in-memory fake catalog. This is actual targeted App validation, not the earlier
compile-only state; it does not alter or combine with the separate `118/110`
observation result. EF, filesystem, Root, Host, SQL/software data, Native process
and product UI remain unverified.

The Query run does not widen display identity. Labels can still collide for the
same basename with different arguments, so selection remains by `Ordinal`.
The separately scoped Desktop `6` result is recorded below, and arbitrary
bad-binding recovery remains `KnownOpen`.

## Launch ledger

`ISoftwareLaunchLedgerStore` is the thin durable contract for a future launch attempt.
`SoftwareLaunchLedgerIntent.FromPlan` creates an immutable intent with an independent
`LaunchId`, the explicit selected `LaunchOrdinal`, package/metadata/lifecycle versions,
payload/executable identity, an independently computed versioned `ConfigFingerprint`,
and the original import fingerprint retained as history. The launch-config fingerprint
binds the selected executable path/length/SHA, every argument, working directory and
current package/metadata/lifecycle identity. Same `LaunchId` plus the same intent is
idempotent; a different intent is a typed conflict. Same transition ID plus the same
transition payload is also idempotent. The store must commit `Starting` before any future
OS process creation and must return a durable acknowledgement.

`SoftwareLaunchLedgerStateMachine` requires `Starting -> CreatedSuspended -> Running`,
permits `Starting|CreatedSuspended|Running -> Unknown`,
`Starting|CreatedSuspended|Running|Unknown -> Exited`, and `Starting -> NotStarted`.
The durable
`CreatedSuspended` row carries the actual process identity before the single resume.
`Starting`, `CreatedSuspended`, `Running`, and `Unknown` are nonterminal. Only the future trusted launcher's
controlled process-tree exit observer can supply `SoftwareLaunchControlledTreeExitEvidence`.
Root PID exit, Host close, or disposal of a tracked handle is not that evidence.
`NotStarted` is a separate terminal only when no process was created; ambiguous creation
is `Unknown`. Both evidence forms must carry and match the current `LaunchId` and
`ConfigFingerprint`; mismatch is rejected. A repeated transition ID with different payload
is a conflict. An Unknown attempt is never automatically assigned a new LaunchId or
restarted.

PID, process creation time, and job references are nullable historical metadata. They
are not a process handle, liveness proof, reuse capability, or authority.

`SoftwareLaunchLedgerBlockerProjector` projects all nonterminal ledger rows as completion
blockers, optionally filtered by the exact package/asset identity. An incomplete or
invalid read is `Unknown` and must also block normal completion. This projection does not
grant a process, root, lease, lifecycle mutation, or Host-close authority.

The reader/projector is the intended narrow seam for normal close, startup recovery and
an asset-scoped library-lifecycle blocker adapter. Those consumers must treat every
`Starting`, `CreatedSuspended`, `Running`, `Unknown`, or unreadable ledger observation as a block; none may
convert a historical row to `Exited` merely because a process handle disappeared or a
Host stopped. This slice does not add a global lifecycle blocker enum, register the
store, provide a launcher, add a UI action, or acquire a root/process capability.

`ISoftwareLaunchAdmissionGate` closes the race between a reader check and a new launch.
The future trusted launch path must hold `BeginAttempt`'s startup lease from admission
through durable `Starting` and actual startup/observer registration. Once a durable
`Running` or `Unknown` attempt has a separate genuine process/session owner, that owner
and ledger take over and the startup lease may be released. Lease release is not process
exit evidence and does not release a future root/process owner.
Normal close must call `SealForShutdownAsync` before Host disposal and must not treat a
blocked/unknown result as stopped. If an existing maintenance lease makes a shutdown
call throw the typed `SoftwareLaunchAdmissionException` with `AlreadySealed`, that shutdown
was not accepted and installs no permanent seal; the caller must release no Host/root
resource and may retry with the same gate after the exact maintenance lease retires. A
shutdown accepted without that maintenance conflict, and the pre-canceled shutdown path,
remain permanently sealed. Every retry must join/read the ledger and reach `Ready` before
Host disposal. Library lifecycle, migration and backup must hold
`SealForMaintenanceAsync`'s lease across the actual protected transaction/operation.
That method waits for in-process attempts to join and then requires a complete empty
nonterminal ledger observation; it never kills a process and does not substitute a
reader-only precheck. These guarantees are active only after the real future launch and
maintenance callers are wired to the same gate instance.

## Producer seam

`SoftwareLaunchProducerRequest` and `ISoftwareLaunchProducer` define the application-level
producer pipeline. The ordering is fixed: startup admission, creation of one
resources-only launch holder, acquisition of the actual managed infrastructure's private
verified launch-use bound to that same holder, current catalog/planning, asynchronous
verified target resolution, durable `Starting`, `CreateSuspendedAsync`, durable
`CreatedSuspended`, then one resume attempt and durable `Running`/`Unknown`. The
producer awaits the private verified-start bridge end to end; it does not use
`Task.Result` or `GetAwaiter().GetResult()` to bridge that call.
Transition responses and ambiguous append failures are accepted only when
`ValidateTransitionReceipt` confirms the complete durable receipt for the same
transition. Recovery uses the same transition/idempotency rule or an exact lookup;
it never writes `Unknown` against a stale revision to advance a newer current row.
Recovering an existing `Starting` row with the same `LaunchId`, intent and
`RecordedAt` does not prove that this attempt created it, so a lost start response
must remain `Existing`/`Unknown` and must not trigger a Native OS attempt.
The first local process exit fixes the durable before-record and pending exit transition.
A later refresh that changes intent, revision/time, state, metadata or evidence is
rejected before append or close; after an exact durable head is available again, the same
run may continue. A pre-existing `Exited` without that pending transition is not accepted
as a newly manufactured exit receipt.

The holder owns launch processes and typed retained database/staging children. It never
owns or closes the private launch-use, session, borrowed parent or outer run. A child
close is confirmed independently through the existing actual close-acknowledgement
contract; a missing acknowledgement, a false acknowledgement, or a failure remains
attached to the same child and does not count as a successful repeated no-op. Resource
closure is reported only after every retained child has an actual successful close, and
the private launch-use is not disposed until that closure is confirmed. Whole-tree
lifetime resolution is separate from resource closure.
Run refresh retains the original process metadata from the actual owner. A later
`Exited` record with the same intent, revision, time and evidence but different metadata
is not accepted and cannot release resources or the parent.
The actual bound process identity and durable historical metadata remain separate: a
null historical metadata value can be valid when the same run has exact held process-tree
exit evidence and no trusted historical value was established, while a different non-null
metadata value cannot replace the bound owner. Once durable history records A, a later
null metadata value or reduced revision cannot wash the exit into success.
`CreatedSuspended` itself requires a complete positive PID and process creation time with
a non-empty Job reference; null history is limited to the legal
`Starting`/`Unknown`/`Exited` recovery shapes and never weakens the held owner identity.
The attached actual process metadata A is the trusted owner. `CreatedSuspended`
requires a present native `created.Metadata` equal to A; a missing or different
value does not append that state or resume, and bounded cleanup plus the resulting
Unknown history remain tied to actual process A. Unknown creation likewise records
actual A rather than deriving durable history from the native DTO.
The ledger store still accepts a public Unknown transition with explicit null historical
metadata. A consumer fixture may append that legal transition from a complete
`Starting` intent and then exercise the same Run's Find/exit path; this does not
claim that Start naturally generated null history or that a real store or database ran.
If the resources-only owner has no actual process metadata, the run may be returned as
Unknown but Wait/cleanup fails with `software.launch.run_actual_owner_unknown` while
retaining the same resources and parent. Ledger history is never used to infer that owner.
A typed retained owner encountered during a later refresh must re-open the effective
child-cleanup path even if an earlier resources pass closed; its real dispose/
acknowledgement must complete before a retried parent close. The prior
`SoftwareLaunchResourcesClosed` value and a repeated no-op do not waive that owner.
Reopening for that child does not revoke an already confirmed process close: the actual
owner retains its immutable process-close fact and metadata binding independently.

## Launch service and strong owner (WIP)

`SoftwareLaunchService` is the narrow Application facade over
`ISoftwareLaunchServiceBackend`. Its request contains only the explicit `LaunchId`,
`AssetId`, expected metadata/lifecycle versions and launch ordinal; it contains no root
lease, Host use, executable inference or caller-selected capability. Construction is
inert. A repeated `LaunchId` with the same intent returns `Existing` with the same
`SoftwareLaunchRunOwner`; a conflicting intent returns `Blocked` without replacing the
retained owner.

The service registry remains strong when a caller drops the result or the start task.
`CloseAsync` seals new starts, joins current owners and returns
`SoftwareLaunchServiceCloseObservation`. `AllOwnersReleased` means only that the launch
owners completed cleanup; it is not evidence that writers stopped. Active, Unknown or
failed owners remain in `ActiveOwners`/the service and are never automatically killed or
restarted. `DisposeAsync` calls the same close path and reports unresolved owners as
Unknown through a stable `SoftwareLaunchOwnerGroup`. The group exposes the same `Owners`
and repeatable `DrainAsync`; after a later terminal receipt the caller can drain that
same group without replacing the owner. Duplicate owner references are retained once.

`SoftwareLaunchRunOwner` owns one run plus optional retained resource. Cleanup requires a
terminal ledger record, then closes and acknowledges the retained child before disposing
the run parent. Nonterminal/Unknown owners, child Ack `false` and parent cleanup failures
retain the same owner for a later exact retry; a later no-op cannot replace a missing
acknowledgement. A retained resource without the close-acknowledgement contract fails
without being disposed and cannot reach the parent close. The production held-resource
chain exposes its actual resources-closed state as Ack; the Host+resources retainer
confirms only after resources close, Host disposal and any parent Ack all succeed.
A retainer-only owner can use the same typed group drain only when its own lifetime and
cleanup acknowledgement are proven; otherwise it remains active and Unknown.
Typed import/staging/launch failures are traversed through their inner/aggregate chain;
each new retained child is adopted by the same owner once, then participates in the
normal child-before-parent cleanup.

`ISoftwareLaunchRun.ProcessMetadataBinding` exposes the run's trusted actual metadata.
A null `Starting` metadata may later establish that exact binding, including over a
multi-step `CreatedSuspended` path; a different metadata value is rejected. If the
initial record, run identity/current record or binding is inconsistent, the owner is
retained with `BindingFailure` instead of throwing away the run/retainer. The service
registers that same owner and reports `service.owner_binding_unknown`; Wait/Drain fail
closed without cleanup until binding is valid.

`SoftwareLaunchServiceTests` (`18`) and `SoftwareLaunchRunOwnerTests` (`16`) form the
current `34` App/fake definitions (`18` + `16`) inside the fresh04 `118/110`
four-class development result. A run with a real owned `ISoftwareLaunchRun` starts one
service-owned observation per `LaunchId` before `StartAsync` returns; it uses
`CancellationToken.None`, independent of the request/page token, and never restarts or
recovers by polling SQL. `RetryObservationAsync` explicitly starts one new observation
after the previous task completed; its caller token only bounds that caller's wait for
the result.

Observation state distinguishes current failure from stable history. A normal faulted
task remains `Faulted`; successful terminal cleanup reconciles it to `Completed` and
clears the current failure while preserving the first primary, cleanup failures and
ordered historical exception references. Two successive Wait failures remain primary
history; only a failure from real child/parent cleanup is classified as cleanup history.
An external owner Wait/Dispose that really releases the captured owner also reconciles
the observation and latest record without requiring `Service.Close`; no-owner retry
returns that final snapshot without a stale owner overwriting a newer entry. Mixed
aggregates preserve their root and ordered inner references: a plain Wait child remains
Primary while an exact cleanup-code child is recorded only as CleanupFailure.
A late observation catch or stale Unknown success checks the captured owner's current
released state under the same lock; after external release neither one can overwrite
`Completed`, the latest record or the preserved failure history.
`CloseAsync` joins observation tasks before
the owner group drain; its `Failures` contains only currently unresolved join/wait/cleanup
failures, not already-recovered history. The tests cover cancellation, dropped
result/task, duplicate-observation avoidance, fault/Unknown retry, owner history,
child-before-parent, false/missing Ack, OwnerGroup dedup and no auto-kill/restart.
All of this remains App/fakes and does not execute managed lease, Root, Host, SQL, Native
process or UI behavior.

## Desktop launch dialog (source implemented)

The current Desktop consumer is source implemented and has a bounded primary
source review; it is not a completed UI or product scenario. `LibraryViewModel`
enables the launch action only for one selected, Active `SoftwarePackage` whose
storage root is `Software`. Opening the dialog freezes only the selected
`AssetId`, metadata version and lifecycle version. It loads launch choices and
never starts a process merely because the dialog opens.

The dialog preserves the actual `Ordinal` for every choice and renders a
one-based, localized display label plus the read-only `SafeLabel`. Selection is
otherwise empty by default, including when exactly one choice exists. Changing
the target, refreshing choices or changing the selected object clears the prior
start identity and cancels the current UI request.

A start reuses one stable `LaunchId` only for the exact tuple of asset, metadata
version, lifecycle version and ordinal; any tuple or choice change creates a new
ID. The start command has no caller-supplied cancellation token and instead
creates a VM-owned cancellation source, while the query path still links the
caller token. Both direct command-entry forms are covered: while the first RPC
is pending, a duplicate entry neither cancels its token nor sends a second RPC;
after completion, the same tuple may retry with the same `LaunchId`.
Generation checks keep late query/start results from overwriting a newer UI
state while retaining ordered failures and the same start-attempt observation
objects for diagnostics. A completed `Started`/`Existing` attempt is not replaced
by a later `Unknown` completion. A selected item must still be one of the current
choice objects, so a stale or forged choice cannot start.

Closing the dialog cancels only its current query caller source and the VM-owned
start source. It does not dispose the Host-owned `ISoftwareLaunchService`,
release accepted launch owners, wait for accepted runs to stop, or imply that
those runs stopped. The close path therefore does not block on the Host-owned
lifetime. The Library view keeps stable failure-holder and start-attempt sources
shared from the dialog after close, so late retained failures remain inspectable
without transferring resource ownership.

The `en-US` and `zh-Hans` resources each contain the same `27` launch-related
keys as a source-level alignment check; this is not visual or linguistic UI
acceptance. The current `SoftwareLaunchViewModelTests` point defines `33` cases
across `25` methods and passed `33/33` with no failure, skip or extra result in
the independent five-project VM development run; the full `11888`-input post had
no drift and no owned process remained. Its `55241`-byte TRX (`C56AAF61...`) and binding
(`FD640C79...`) are bound to VM source
`27196` bytes / `70DEED05...`, tests `62382` bytes / `6810FD92...`, and the
five-project input specification. The run exercised the existing .NET SDK,
WinAppSDK/XAML framework/tooling and fake service/UI dependencies; it did not
show an actual dialog or product window, start software, or validate real
Host/Root/SQL/software Native/FS recycle behavior.

The initial `CDB1...`/VM01 `32`-case point was analyzer NoTRX with `32` NotRun.
The `8018...`/VM02 successor actually executed `32` cases and produced `31`
Passed and `1` Failed. The current `70DEED05...`/`6810FD92...` VM03 point
defines `33` cases across `25` methods. The E075 non-candidate and the
timing-warning plus `AUDIT6B429` diagnostics remain distinct historical records
bound to their earlier source and inputs; none is replaced by the current
`33/33` result.

## Desktop shutdown bridge

`AppShutdownCoordinator` optionally consumes `ISoftwareLaunchService`. For a Ready
admission it calls `CloseAsync` before UI/media teardown and Host stop; AlreadySealed or
Blocked/Unknown admission exits without service close or teardown. Only
`AllOwnersReleased && ActiveOwners.Count == 0 && Failures.Count == 0` permits continuation.
Close exception/cancellation, active owners or current failures retain the Host and may be
retried by the same coordinator. `AllOwnersReleased` is not writers-stopped evidence.

`SoftwareLaunchShutdownCoordinatorTests` defines `6` fake Facts and passed `6/6`
in the independent Desktop02 development run. Its `11521`-byte TRX
(`BE9F...`) is bound to fixture `19499` bytes / `547C...`, methods `A3E3...`,
inputs `BC33...` and binding `E052...`. It checks the real
`AppShutdownCoordinator` with fake service, admission, UI and Host dependencies:
ready ordering, early exits, current-failure codes, linked-token waiting
cancellation and same-coordinator retry.

The run exercises the established WinAppSDK Bootstrap, Undocked Native and XAML
tooling layers. It is not product App, real Host/Root/DB/SQL/software Native or
product UI acceptance, and it does not cover an arbitrary OS no-UI matrix. The
production projects built during the run contained the current
`11FF...`/`A0B56109...`/`BC36F2E5...` source inputs; that build output does not
establish Csc invocation, an old DLL byte identity or DI resolution.

`ISoftwareLaunchNativeProcessFactory.CreateSuspendedAsync` is the explicit asynchronous
native boundary. A definitive `NotCreated` result may become terminal `NotStarted`;
ambiguous creation or resume is `Unknown`. `CreatedSuspended` requires the returned
metadata to equal `created.Process.Metadata`; an unconfirmed acknowledgement or metadata
mismatch must not call `Resume`, and an exact never-resumed owner is closed with
`TerminateNeverResumedAndWaitAsync`. The native owner keeps exact process/Job handles and
exposes only metadata, one resume operation, tree-exit observation and that bounded
pre-resume cleanup. No PID, Job name, completion notification, cancellation or handle
close is by itself a complete-tree exit proof.
Resume, tree-exit wait, never-resumed termination and disposal share one async
serialization gate. Resume and terminate claim mutually exclusive state before their OS
operation, so a checked-then-collision window cannot resume after terminate began or
terminate after resume succeeded. This remains source/static behavior; no real
concurrent Native operation is included in the current evidence.

The Windows adapter awaits the exact private verified-start bridge, creates a
non-kill/non-breakaway Job, associates its completion port before assignment, creates the
exact application suspended without handle inheritance, assigns it to that exact Job,
and returns the suspended owner. The adapter does not write the ledger and does not
resume. The producer validates the returned process identity, appends the exact durable
`CreatedSuspended` acknowledgement, and only then performs one resume followed by the
durable `Running` attempt. Completion messages are advisory. Tree exit requires the held
root process handle to signal and the held Job to report zero active processes. This
adapter remains source-only in the current slice: the managed infrastructure can
register the source chain, but no real process/Job, database or Host execution
is claimed.

Each owned kernel handle records whether `CloseHandle` was actually invoked and returned
true, together with the first Win32 error. `SafeHandle.IsClosed` or a later no-op Dispose
is not a successful close acknowledgement; unconfirmed handles remain attached and block
parent/root release.
