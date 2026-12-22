# Software import and source-cleanup decisions

This folder defines the Application contracts for software-package import and the
non-destructive source-cleanup decision path. These contracts do not grant a
filesystem, deletion or process capability.

## Import

[`SoftwarePackageImportService`](SoftwarePackageImportService.cs) validates the
explicit import request, holds startup admission, acquires the same managed
publication use, stages and publishes the payload, then commits the durable
registration. The existing [`ISoftwareImportStore`](SoftwareImportContracts.cs)
ABI is unchanged: its operation, staging, publication-target and committed
receipts remain the import ledger API.

## Source-cleanup decision

[`ISoftwareSourceCleanupStore`](SoftwareSourceCleanupContracts.cs) exposes only:

- a read-only observation by `ImportOperationId`;
- an explicit keep decision bound to the same import, intent fingerprint,
  published identity and expected cleanup state.

The observation may carry the immutable import intent and published identity as
provenance. It does not expose a new path-derived capability. `SourceFullPath`
must never be treated as authority to delete, move, recycle or open source
content.

The initial durable cleanup value remains `Kept`. That value means no explicit
persistent cleanup decision exists and the source is retained by default; it is
not proof that a user was never asked. `Eligible` requires all of:

- the import is `Committed` with `Confirmed` commit knowledge;
- the source kind is `Directory`;
- a complete published binding exists;
- the registered package, payload, publication, target identity and asset are
  internally consistent;
- the asset remains in the `Software` storage root with `Active` lifecycle.

Any missing, stale, unknown or mismatched fact makes the observation ineligible.
An explicit Keep is a compare-and-set from `Kept` to `Declined` for the exact
same import, intent fingerprint and published binding. After a caller reads back
`Declined`, repeating the same binding with `ExpectedState = Declined` is
idempotent; a stale `ExpectedState = Kept` request against current `Declined` is
a CAS conflict. `Completed`, `Failed` and `Unknown`
are never rewritten from `Kept` or `Declined`, because those states represent a
physical cleanup outcome that this card does not implement. The keep transition
changes only the cleanup state; the original operation `UpdatedAtUtc`,
`CommittedAtUtc`, import state, commit knowledge, publication, package, manifest,
launch configuration and error code remain unchanged.

An uncertain decision acknowledgement is not retried as a new import or
decision. The caller reads the same `ImportOperationId` to observe whether the
decision became durable.

## Desktop post-import cleanup decision

The current Desktop consumer is source implemented and has passed a limited
VM/fake/static development run; it has not run in an actual UI.
`ISoftwareSourceCleanupDialogService.ShowAfterImportAsync` accepts only the
current `SoftwareImportDialogResult` returned by a successful managed folder
import. It does not offer a generic Library-card reopen path: `LibraryAssetDto`
does not carry `ImportOperationId`, and no asset-to-import reverse lookup is
exposed. Using the launch catalog or `PackageId` as a substitute is out of scope.

The service requires a committed receipt with no cleanup-pending failure or
retained resource. It validates the receipt/package/published identity before a
single `ReadAsync(receipt.ImportOperationId, ct)`, then requires the observation
to match the same import, package, intent fingerprint and published binding.
Only a current `Directory` observation with `Kept`, `Confirmed` commit knowledge
and `Eligible` state opens the dialog. Missing receipts/resources, `Ineligible`
or `AlreadyDeclined` observations do not open a fake or repeated prompt.
The Library consumer catches cleanup availability and dialog failures as a
cleanup `Unknown` result with its original failure holders; those errors do not
propagate back and rewrite an import that already committed successfully.

The dialog displays the exact historical source and counts, published payload
path/time, display identity, import/package IDs and current cleanup state. This
is display data only: `SourceFullPath` is not deletion or filesystem authority,
and there is no Recycle or permanent-delete button.

Closing the dialog before explicit Keep records no cleanup decision. A close
button returns the presented `Kept` outcome; cancellation of the caller before
submission returns `Cancelled`. Both close the Keep submission gate and perform
zero decision writes, including if a command races with the close. An explicit
Keep constructs a request from the exact observation binding and submits
`Kept -> Declined`; once that CAS has been submitted it uses
`CancellationToken.None`, so closing the UI does not cancel, roll back or deny
the backend write. The immediate result may be `Pending`, while the same stable
attempt list receives the later `Declined` or `Unknown` result. The shared
session marks itself closed in one `finally` for every normal, cancellation,
pending or failure exit. Close is always requestable, including while busy, an
in-flight CAS or a suspended readback. Closing does not await or cancel an
already-submitted CAS.

On a submitted Keep exception, the dialog reads the same `ImportOperationId`
once. A matching durable `Declined` readback is surfaced without retrying the
CAS; an unresolved result becomes `Unknown`. `WasKeepSubmitted` prevents a
second Keep attempt. Typed primary exceptions, retained resources and ordered
failure holders remain attached without disposing the Host, import, cleanup
service or retained owner. An import that was already confirmed remains
successful even if the cleanup dialog or this late observation fails.

If the dialog session itself later throws, its final outcome still preserves a
confirmed `Declined`; a submitted Keep without a current failure remains
`Pending`; all other unresolved cases become `Unknown`. The UI failure and its
failure holders remain attached, and the shared session's final close cannot
regress those terminal facts.

The current source pins are dialog view model `17263` bytes / `6E88DBF9...`,
dialog service `14353` bytes / `84AD88DE...`, XAML `4175` bytes /
`6E9DEA97...`, code-behind `5778` bytes / `DEF4597C...`, and
`LibraryViewModel` `104966` bytes / `52EA960D...`. The `en-US` and
`zh-Hans` resources each contain the same `20` source cleanup keys.

The independent UI runtime02 run passed `39/39` cases across `20` methods with
no extra, skipped or duplicate results. Its `69545`-byte TRX
(`64032584...`), binding (`5F01D3CF...`) and test source
`52012` bytes / `CE1CC6CA...` are bound to the current Service
`84AD88DE...` and the five-project input set. The `11898`-input post had no
drift, no owned process remained, and the approved .NET/WinAppSDK/XAML framework
layer completed. This is limited VM/fake/static-seam development verification,
not actual Dialog Show, product UI, Host/Root, EF/SQL, filesystem, physical
recycle, software Native, complete S1/30-stage or release acceptance.

The earlier UI runtime01 result remains separate: Service `CS8762` stopped the
tests before execution as no-TRX with `39` NotRun, and the accompanying WMC cause
remains Unknown. That failed/original-source point is not replaced by runtime02.

## Registration and current limits

The managed Infrastructure path aliases the existing real
[`EfSoftwareImportStore`](../../../TraceFold.Media.Infrastructure/Persistence/EfSoftwareImportStore.cs)
singleton to both import and source-cleanup ports. Construction and service
resolution are inert, and legacy/default registration does not expose the
cleanup port.

No schema, migration, cleanup enum value or generic store framework is added in
this source slice. There is no physical recycle/delete executor, Shell operation,
source filesystem I/O, database execution or Native process work. The Desktop
cleanup prompt is source implemented and NotRun, not UI acceptance.
The existing primary exception and retained-resource ownership remain the typed
failure path.

An independent AppFacade/memory-fake development run passed `39/39` cases across
`12` methods. The original exec session `14547` exited `0` and its owned-process
count was `0`; the bound actual-input count was `6530`, with no post drift. The
`68235`-byte TRX (`6AE73303...`) and binding
(`2053555` bytes / `B8DBFA32...`) are bound to the current cleanup contracts,
service and test sources (contracts `3214` bytes / `8AB21BA9...`, service
`3275` bytes / `5E770093...`, tests `33164` bytes / `2307670C...`). That run is
limited to the cleanup facade and in-memory fake store: it does not execute the
real EF store, SQL, source filesystem access, physical recycle/delete or UI.
The earlier runtime01 NoTRX result caused by test type/analyzer failures remains
a separate historical point and is not replaced by this `39/39` result. This
remains bounded AppFacade-source verification, not complete S1 or physical
cleanup acceptance.
