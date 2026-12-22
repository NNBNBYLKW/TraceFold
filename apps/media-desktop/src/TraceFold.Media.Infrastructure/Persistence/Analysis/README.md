# Analysis persistence rows

Status: **The six original row/codec `.cs` files are covered by the 08
production binding. The later generation-control ACK row/codec,
`EfAnalysisGenerationControlStore.cs` and two generation persistence
configuration classes were compiled by the pre-wiring 71977 binding. The
prior integrated generation-control version applied both generation
configurations to
`MediaDesktopDbContext`, added the
`20261108053000_I0AnalysisGenerationControl` migration source plus snapshot
block, and the actual 36412 build completed with exit 0, producing the
migration PE and Infrastructure DLL `77040F…`. EF 10.0.11 reported
`No changes have been made to the model since the last migration.`
(`3DC54DB13539A532CA928427C6FF94527A411E6589E31B74FD8D4E52F126096B`,
26840 bytes). That is model/snapshot consistency only: the migration was not
executed, live SQL CAS and authority are unverified, and the store is not
registered in production DI. Four design-time roots each had their DB/WAL/SHM
files absent before and after. The 3DC54 result covers Generation only. The
current source now also applies the Grant and Grant-revocation ACK
configurations and adds the
`20261108061000_I0AnalysisGrantPersistence` migration source plus snapshot
block. That later Grant/ACK source was compiled by the original
`52625→f613ba`/tool-0 library run (physical RESULT
`9970/7057A249552D97BE902492F2DB7E735C4D34051C347AF2D0BED853F11C05761B`,
Infrastructure DLL `C52E…` plus six expected migration/type PEs) and was
separately EF-model-checked by the original `1b879a`/tool-0 `-02` run with EF
10.0.11 `No changes…` (physical RESULT
`34159/686929CB0FD783D94BFE4D0E886CC3619BF2FF4BD317CBC2E991252F528FFF1B`).
Twelve exact design-time DB/WAL/SHM paths were absent before and after, with
empty post environment changes. The Grant migration has not been applied, and
real SQL CAS/authority remain unknown. The Grant query behavior remains unrun
and unregistered. The external space activation ledger codec was
compiled by the original `20069→17620b`/tool-0 production-binding run (physical
RESULT `13439/3BAE39F09AB886AA9C0699050C401ACA679DFAAFA4EE88AB999570738C72AA8F`,
Infrastructure DLL `3689472/53643840…`, four ledger PE types). Its five
Infrastructure.Tests definitions in
`AnalysisSpaceActivationLedgerCodecTests.cs` (`10569B`,
`94C068289CD5E1DAD16BA48E00FEF6D04ADFD138CCDA19A170CADF81BC0D26E6`) remain
**NotRun**, and the codec is not a publication or authority verifier. The new
grant transactional write source was included in the later production compile
described below, but remains NotRun: it has no actual SQL proof and no real
authority provider is registered. A still later space-bound generation store
and current-space activation verifier were production-compiled together with
the space-bound grant validator; their behavior remains NotRun, with no
production DI, SQL execution or live authority.**

The current `EfAnalysisJobStore` source point is
production-compiled/NotRun/NotWired and its migration is not applied. Its three
compiled files are `EfAnalysisJobStore.cs` (`29592B` / `33BEE0FD…`),
`EfAnalysisJobStore.Writes.cs` (`76253B` / `D9B82429…`) and
`AnalysisJobControlAuthorityGate.cs` (`3076B` / `1E6A9F46…`). The source covers
the nine current `IAnalysisJobStore` methods, not the Artifact Store, scheduler,
worker or product path.

An earlier actual production compile attempt bound to this source completed its
original outer handle and full post with zero owned processes, but the SDK
exited 1 with
0 warnings and 4 errors, so it produced no successful new DLL. The diagnostics
were one Job Writes `CS0136` caused by the local `snapshot` name collision and
Grant Writes `CS0246` twice plus `CS1503` caused by the missing EF Storage
import. The first-failure Job source remains `76226B` / `6C366094…`; the first-
failure Grant source remains `45529B` / `F09906B8…`. The fixed sources are Job
Writes `76253B` / `D9B82429…` (the local was renamed to
`candidateSnapshot`) and Grant Writes `45574B` / `1D5BA08B…` (only the required
`Microsoft.EntityFrameworkCore.Storage` using was added). The first-failure
source and result remain preserved and are not relabeled as passed.

The subsequent same-scope production compile reached original handle `23776` /
full post with zero owned processes and SDK `73468` exit 0, 0 warnings and 0
errors. It produced the actual Infrastructure DLL `4242944` bytes with SHA-256
`125953FA3DC6EF410B4D0881135D8E4C18CB9AD604B1CF410B8192BBCA0DB5D4`.
`artifacts/reports/plan-foundation-20261025/i0-job-persistence-production-runtime-20261109-02/RESULT-01.json`
is `19528` bytes with SHA-256
`7197BEC79A6456518D139A7089396ADAD98D3F7FE7C2A864219DEB5E23068AC8`.
This is production compilation only. Independent review passed for that compile
scope. The completed build bound the earlier README snapshots
`76768BCD…` (Application) and `C0530A89…` (Infrastructure), not these current
physical bytes; this paragraph was synchronized after the full post.
SQLite/EF/model execution, migration application, real-space behavior,
production DI, Host, UI and product behavior remain NotRun or NotWired. The 12
job-store test definitions are outside this compile and remain
NotCompiled/NotRun with no TRX.

### Manual revision production compile

On 2026-11-14 the current Manual mapping/reader/Store/Writes/gate source was
included in the bound three-library production build and its actual terminal
full post. Binding `A438AC703824FFD699CE9DA4E79DDF215CFD30CD735A35DFD9626984A670659C`
was executed by SDK PID `57444`; the build exited 0 with 0 warnings and 0
errors, all 8,817 bound input files remained unchanged through the post, and
the actual Infrastructure DLL is `4312064` bytes with SHA-256
`11BC1D2E1EE62F7FE40805173E76A37185C29C9217F1B6D073915AC32651E92A`.
The immutable runtime evidence is
`artifacts/reports/plan-foundation-20261025/i0-manual-revision-production-runtime-20261114-02/RESOURCE-RECEIPT.json`
with SHA-256
`6B93E1125AFFF4278E42C780B25A37D0833FBF15B34FD3EC3F7B580C7BA22E1C`;
the controller's terminal receipt is `CONTROLLER-RESULT.json` with SHA-256
`436752E7B223A3EB6B7886BDE06DC77DAF1626852B3F09F3CFE542356E64943D`.
A later primary limited review separately checked these originals and the
`5D347D79` result. These runtime artifacts are local evidence and are not
included in a fresh clone; this README describes the synchronized post-run
state.
This is compile-only evidence. `CompilerInvocationObserved` remains Unknown
because an incremental build can legitimately reuse outputs, so the result
does not prove a per-file non-incremental compiler invocation.

The current Manual mapping/reader/Store/Writes/gate source is dormant and
production-compiled/NotRun/NotRegistered/NotWired. It has no migration,
snapshot entry, DI registration or production append authority. Successful write, head CAS,
revision+head atomicity, database constraints, granted authority and
unknown-commit retry are DeferredUntilMappingRegistered. The final test
definition pin is `39391B` /
`1EEEC22085AC6E1FB0A6A5E9A17FDBBE901D1757852EFDC1B50A5FB7A8722ACB`,
with 11 Facts. It is NotCompiled/NotRun with no TRX. Primary limited static
review PASS covers that exact definition only and does not claim behavior; no
test is claimed passed.

That combined production build used original handle `56861` and reached
terminal/full-post with tool result 0. RESULT
`1BA3AC154FF58AF15EBF0DF9F2731356B9A3EE5A3B177D0C55C62025C86D15E6`
shows 0 warnings and 0 errors. The actual Infrastructure DLL/PE is `3799040`
bytes with SHA-256
`45C40545CD70E99B3FE77F8BE853B53DDA4F5CE53EF8055F363396F15D9631F1`.
Passive metadata found `EfAnalysisGenerationControlStore`,
`CurrentSpaceAnalysisGenerationBoundaryVerifier` and
`EfAnalysisGrantValidator`. This is compilation and passive metadata only: no
SQL/EF execution, migration, managed-space lease, Host/UI, DI or behavior was
exercised.

The consent-source contracts, canonical identities and pure rules were also
compiled by the later repaired production/Infrastructure.Tests graph. They
remain NotRun/NotWired: no consent persistence, Infrastructure validation
consumer, production gate, DI registration or confirmation UI is connected.

### Repaired production and original Infrastructure.Tests build

The later 06 build reached actual SDK exit 0 with 0 warnings and 0 errors. The
recorded post did not confirm the required original test assembly at the bound
output location; the cause is Unknown, so validation stopped without DLL
diagnosis or retry. All three owned Gate Facts remain NotRun with no TRX, and no
test fixture was created. Specialty Infrastructure.Tests DLL diagnosis/rebuild
remains paused. The earlier 05 build failure remains separately preserved and
is not relabeled by this successful compile.

The current consent-source persistence point adds head and immutable operation
rows, their configurations, a coordinator, `MediaDesktopDbContext` mappings, a
`20261108150000_I0AnalysisConsentSource` migration source and model-snapshot
entries. The 02 production build reached original handle `61169` /
terminal-full-post `527c0f` with SDK tool exit 0 and 0 warnings/0 errors. The
tested final coordinator is `43422B` / `168DF256`; the actual Infrastructure
DLL is `3921408` bytes with SHA-256
`951F6C0C5FA3DFF27FEEE65D73EA6A03B7AF380637E9020BEC9CF213096CAFC4`,
and passive PE inspection confirmed all seven expected types.

Persistence remains NotRun/NotWired: the migration has not been applied, no EF
model or SQL transaction has executed, and no production DI, consumer, real
confirmation, authorization or product behavior is connected. The original
Infra three owned Gate Facts remain NotRun with no TRX. This current README
update does not alter the earlier fixed App-eight input snapshot.

The subsequent Grant-consumer revision of
`EfAnalysisGrantPersistenceStore.Writes.cs`, `EfAnalysisGrantPersistenceStore.cs`,
`EfAnalysisGrantValidator.cs` and `EfAnalysisConsentSourceCoordinator.cs` is
production-compiled/NotRun/NotWired. Original handle `4855` reached
terminal/full-post `258643` with SDK/tool exit 0 and 0 warnings/0 errors.
RESULT `93413AF0` is `20682` bytes with SHA-256
`93413AF09DC05BCED6B94CDBFB4C1AECC5EC84805AD9BDF9FCFDDA79E9C62A7B`;
the actual Infrastructure DLL is `3930624` bytes with SHA-256
`5E2050DFA01924289A83F62311AA97D3B0712D640B755C94D69E1DB1C08EC38C`.
Passive PE inspection confirmed six expected types and ten expected methods.
The source consumes the current source head, original confirmation receipt and
real target in the same protected transaction path, but no SQL, real user
authorization, DI composition or product behavior has executed. The earlier
seven additional synthetic test definitions outside this production graph passed
source review only and remain NotCompiled/NotRun, not passed tests; five newer
definitions are also source-reviewed and NotCompiled/NotRun, bringing the
reviewed external set to 12. The
original three Infrastructure Gate Facts remain NotRun with no TRX; the earlier
test-assembly absence is still Unknown and its diagnosis/rebuild remains paused.
The trusted consent command implementation and contract surface were
production-compiled under original handle `29156`, whose full post closed with
SDK/tool exit 0 and 0 warnings/0 errors. Passive PE passed 10 expected types,
30 methods, 2 enums and 8 constants. `RESULT-01.json` is `32093` bytes with
SHA-256
`17A6298C611AD2A632B462B3B34DDFD01D1DF04EF8CF5346444EAAD1852E2C15`;
`PASSIVE-PE-RESULT-01.json` is `12586` bytes with SHA-256
`4CA42846A1D0952F96491AEB73738EF564F95E43348DF2AAB5E5E2962765A5F9`.
The implementation remains NotWired and its behavior is NotRun: no real user
confirmation or dialog, persistence transaction, SQL/EF, fixture, TRX, DI, Host
or product path was exercised, and the five newer external test definitions
remain NotCompiled/NotRun.

The subsequent merged production retry (`E5F-02`) compiled the grant write
source and activation publication source. Original merged handle `55709`
reached terminal receipt `19eaf1` with tool exit 0, no owned process remaining,
and unchanged input/environment post receipts. Its RESULT is `15640` bytes with
SHA-256
`F5BE47BE648F6BB09D1F87734C20CF8F2025DD8F987D78AD4F28CF3454C2BB63`.
The actual Infrastructure DLL is `3746304` bytes with SHA-256
`94667BFB03DBE63EC6A55ADFB75754F35BC7E1200404CF37835856DD8E72836B`;
passive PE inspection found Create/Revoke MethodDef rows `4705`/`4706`, the
expected `EnsureAnalysisSpaceActivation` method plus the internal gate/result
and activation result type families. This is production compile evidence only:
SQLite transaction behavior, grant authority, activation-ledger I/O, DI
registration and product behavior remain unexecuted.

The final `3BBA` integration compiled the same grant persistence and real-space
gate implementation with the actual host-managed context wrapper. Original
handle `21176` reached terminal receipt `3250bb` with tool result 0 and a
healthy post receipt. Its RESULT is `15881` bytes with SHA-256
`CD890DF24EC4606A5199AE0B683DE6C1FACE5D251784762A33E8F9167CE17E6D`;
the actual Infrastructure DLL is `3768832` bytes with SHA-256
`219C922EFD90148681EB3243FBC0A235D02107717E3841F0FD6E335BBA10D56F`.
Passive metadata contains the expected `AnalysisGrantPersistenceSpaceGate`,
`IAnalysisGrantPersistenceContextUse`, `OwnsManagedBinding` and all four grant
store entry methods. This is production compile/PE evidence only. Real close
behavior, Host execution, SQL, registry I/O and activation-ledger I/O were
not exercised.

The later `21FF` production reader compile included the existing publication
entry and the new read-only activation entry. Original handle `69544` reached
terminal receipt `31567b` with a healthy full post and zero owned processes. Its
RESULT is `14841` bytes with SHA-256
`2B56C3A516E975EDF15938161A72F24291BEFD8542D65537FCCD08EF3C89DFF5`;
the actual Infrastructure DLL is `3776512` bytes with SHA-256
`814783C5103449AD09431941E3719760D1612D3BED47A125E2872CFC2C672012`.
Passive metadata contains both the top-level read/Ensure methods and all three
new read-result types. The canonical activation filename remains
`analysis-space-activation-ledger.json`. This remains compile/PE evidence only:
no real ledger I/O, SQL, authority, Initializer behavior, DI registration,
behavioral execution or legacy Infrastructure.Tests execution was provided.

## Current surface

- `AnalysisGrantPersistenceRow` and `AnalysisGrantPersistenceRowCodec` retain
  the grant target, locator, sorted capabilities, source revision/restore/
  revocation generations, expiry/revocation state and a full canonical-record
  SHA-256. Decode reconstructs through `AnalysisGrant.Create` and
  `AnalysisGrantPersistenceRecord`; a historical grant remains data and never
  becomes a live capability.
- `AnalysisGrantPersistenceConfiguration` maps the grant row with
  `(space_id, grant_id)` as its primary key and
  `(space_id, revocation_id)` as a unique index. SQLite permits multiple null
  revocation IDs in one space and rejects duplicate non-null values in the
  same space. `EfAnalysisGrantPersistenceStore` implements
  `IAnalysisGrantPersistenceStore` with an assigned `SpaceId` query partition
  plus two optional internal gates. Reads require a retained exact managed-space
  use carrying the real claim lease, data-root identity, database-file identity
  and a context opener bound to that same database. Missing, Unknown or invalid
  access fails before an EF context is opened. Historical create/revoke replay
  runs only after that space check and the row/ACK codecs plus the existing pure
  replay rules succeed; replay does not open a write transaction or require new
  write authority.
- The current source applies both `AnalysisGrantPersistenceConfiguration` and
  `AnalysisGrantRevokeAckPersistenceConfiguration`, and the
  `20261108061000_I0AnalysisGrantPersistence` migration/snapshot source defines
  the grant and revoke-ACK tables. These are current source declarations, not
  an integrated compile/model proof or executed schema.
- `AnalysisGrantRevokeAckPersistenceRow` and its codec retain one immutable
  historical successful revoke: the six-call request fields, complete expected
  and next generation tuples, normalized revoked UTC, and the B2C6-validated
  post-revoked grant-row SHA-256. Decode requires the post row to match grant
  identity, original authorization revision, and revocation marker/time;
  expected/next generation remain independent ACK fields. It neither reads the
  current generation nor requires the historical grant creation tuple to equal
  the revoke-time tuple.
- `EfAnalysisGrantPersistenceStore.Writes.cs` defines source-only Create/Revoke
  transactions. A new write additionally requires an independent exact-effect
  authorization that remains live through commit. First-phase `AsNoTracking`
  history reads return replay/conflict/Unknown before `BeginTransactionAsync`;
  only a confirmed new effect with verified authorization opens a write
  transaction. The transaction re-reads Grant/ACK/marker state. A complete,
  valid same-ID history/ACK that appeared across the first read is evaluated by
  the same 7A52 replay rules; a marker without ACK or an otherwise unexplained
  cross-phase mismatch returns typed Unknown without a compensating write or
  retry. Existing same-space history is replay-validated before the current
  new-write restriction. A confirmed new Create accepts only an
  `ExplicitAssetSelection` grant with exactly
  `MetadataRuleCandidates`, `WholeAsset`, and null page-order version; it
  re-reads the initialized full source-generation tuple and exact Active media
  asset versions before one insert. Revoke first validates an existing
  same-space ACK by the ACK's own GrantId through the B2C6/C677 row and the 7A52
  historical replay; even the same RevocationId on another Grant therefore
  returns a typed RevisionConflict without a record. CAS updates require both
  the complete expected generation tuple and its already-decoded stored
  generation-row `RecordSha256`, followed by the original grant row CAS. That
  live expected generation is never compared to or written into the grant's
  historical issuance tuple. Before insert/CAS, the exact row to be persisted is
  reconstructed through the existing row codec; the ACK remains bound to that
  post-row digest, and only the decoded canonical record is returned after a
  successful commit, so an initial non-zero-offset timestamp response matches
  later same-ID replay. Cancellation before commit propagates; any cancellation
  or failure from the commit call onward returns typed Unknown for same-ID
  reconciliation rather than claiming rollback. The subsequent current
  consent-consuming revision is production-compiled/NotRun/NotWired. Its Create path
  performs Grant replay before consent/current reads, then in one retained-space
  transaction reads the current generation, source head, original confirmation
  receipt and shared current target, and applies both the grant and approved
  scope windows before inserting the Grant.
- `AnalysisGrantPersistenceSpaceGate` is the source-only first gate for a
  current Host-managed space. It requires the exact
  `CurrentHostLibraryLifecycleGrantFactory`, retained `IRootClaimLease` and
  `IDbContextFactory<MediaDesktopDbContext>` instances through
  `OwnsManagedBinding`, then acquires and checks the factory's actual
  `ILibraryLifecycleHostGrant`. The assigned SpaceId, Host session epoch,
  physical data-root identity, current descriptor bytes/hash and fixed
  database path must agree. A short read-only file pin supplies the current
  database-file identity. The returned use opens its one EF context through
  that same context factory; `VerifyContext` plus concrete `SqliteConnection`
  inspection require the normalized database path and open mode
  `ReadWrite` with `Pooling = false`. No database open/query/write, content use,
  mutation use, WriteGate or default authorization is performed. The context is
  exposed only through `IAnalysisGrantPersistenceContextUse`, so callers dispose
  the provider wrapper rather than the borrowed `DbContext` directly. Context,
  space-use and lifecycle-grant close operations each share one Task/result and
  become closed only after the actual operation succeeds. A failed context
  close, an out-of-order space close, or a lifecycle-grant close failure blocks
  new gate acquisition and retains the actual context/connection, use and
  lifecycle grant/pin in gate-owned unresolved state. It never closes the
  parent lease or context factory and never retries a failed close
  automatically. A newly opened context stays behind the acquisition barrier
  until validation has finished and it is either safely handed off or its
  no-delivery cleanup has reached a real success or retained-Unknown terminal.
  A concurrent space close waits outside locks; if the delivered wrapper's
  shared context-close Task has started, it awaits that same Task before any
  lifecycle-grant close, while an unstarted inverse order is rejected without
  closing resources on the caller's behalf.
- `EfAnalysisGrantValidator` is the current source point of the first
  `IAnalysisGrantValidator` implementation; an earlier version was
  production-compiled by 1BA3, and the current consent-consuming revision is
  also production-compiled/NotRun/NotWired. It retains one exact gate-issued space use and
  provider-owned context; its one SQLite connection lease closes only a
  connection opened by that lease. Inside one deferred
  `IsolationLevel.Serializable` read snapshot on the same context, it checks
  the Grant, global source/restore/revocation generations, durable revocation
  markers, the exact source head and original confirmation receipt, and the
  current target through the shared `AnalysisGrantCurrentTargetReader`.
  `BindGrant` plus both grant/approved-scope time windows must match. The target
  must be Active; every capability in the stored Grant must pass while the
  returned validation remains tied to the caller's original request capability.
  A page-order Comic additionally requires the current active volume/source
  version, non-retired source, matching source length/SHA/order version and a
  current non-superseded order snapshot. After resource release, cancellation,
  trusted-clock non-regression and both Grant and approved-scope expiries are
  rechecked. The current source splits the same checks into
  `AnalysisGrantTransactionValidator.ValidateRequest`, `ValidateAsync` and
  `FinalizePostTime`. `ValidateAsync` requires the caller's already-enlisted
  `IDbContextTransaction` and performs no resource acquisition, commit or
  disposal; the existing Validator still owns the managed space, context,
  connection, deferred transaction and cleanup/post-time sequence. This
  refactor is NotCompiled/NotRun. `Valid` remains historical read evidence, not
  a live capability.
- `AnalysisConsentSourceHeadPersistenceRow` and
  `AnalysisConsentSourceOperationPersistenceRow` are the current
  production-compiled consent persistence records. The head is keyed by
  `(SpaceId, SourceKind, SourceId)` and the operation receipt by `OperationId`.
  Both retain the complete ordered `ScopeEntries` list, capabilities and UTC
  time policy. `ScopeEntries` is LF-delimited, with canonical
  `assetId|locatorKind|standard-Base64(UTF-8 locator data)` rows rather than
  JSON; the codec decodes every item and requires canonical round-trip equality.
  This preserves the explicit group scope without widening it to a source-wide
  business scope.
- `EfAnalysisConsentSourceCoordinator` is the current source persistence
  coordinator; its 02 production-compiled point is historical, while the current
  Grant-consumer revision is production-compiled/NotRun/NotWired. It retains the real
  `IAnalysisGrantPersistenceSpaceGate` /
  `IAnalysisGrantPersistenceSpaceUse` and provider-owned context use through one
  transaction. Historical operation lookup precedes current head/generation
  interpretation. A new head is inserted or updated only when its complete
  prior row still matches the CAS predicate; the immutable operation receipt is
  committed in the same save. Confirmation persists no `AnalysisGrant` row and
  signs no grant. The current pilot accepts only
  `ExplicitAssetSelection`, exactly `MetadataRuleCandidates`, and
  `AnalysisWholeAssetLocator` entries. Migration, SQL execution, DI wiring and a
  real consent/authority path remain unclosed.
- `EfAnalysisConsentCommandService` is the internal implementation behind the
  public one-method `IAnalysisConsentCommandService`. It defensively validates
  and copies library selections, derives the stable source group from schema
  version, Space ID, sorted whole-asset locators and fixed
  `MetadataRuleCandidates`, and creates operation identity itself. Its preview
  transaction reads the complete generation, source-head revision/state, active
  targets and actual display text, then releases transaction, ContextUse and
  SpaceUse before awaiting a constructor-injected
  `IAnalysisConsentReviewDialog`.
- Selection validation first takes one defensive snapshot and never re-enumerates
  the caller-owned list. Preview and reviewed-commit failures retain their
  primary code/cause plus ordered transaction, ContextUse and SpaceUse cleanup
  failures in internal diagnostics. If cleanup follows an already returned
  diagnostic, the original code/cause and failure list are retained first and
  the actual close failures are appended in order; cleanup cannot replace an
  earlier primary failure. The public command result exposes only its safe status,
  operation/receipt association and reason code. A required, constructor-fixed
  internal diagnostic receiver receives the detailed report; its own failure is
  ignored and cannot change or rewrite the business result. Generation/head row
  decode exceptions remain internal causes even when their public result is the
  typed Unknown state. The service checks cancellation before opening the dialog
  and again after the dialog returns, so a dialog that ignores its token cannot
  turn post-cancellation input into a write. A Coordinator historical replay
  maps to the distinct public `HistoricalReplay` status with its original
  receipt and grants no new authority.
- Only an explicit dialog `Accept` creates an internal one-use reviewed
  submission. The Coordinator reviewed path first consumes the submission once
  with `Interlocked`; even a subsequent failure leaves that instance unusable.
  It then reacquires the same gate and checks the same SpaceId, data-root
  identity, database-file identity and descriptor before opening one write
  transaction. That transaction rereads and compares the full reviewed
  target/display/hash/version/page-order set, generation, head revision/state
  and exact time policy, and rejects clock regression and any stale change.
  Confirmation writes only the
  source head and immutable receipt; it creates no Grant and is not wired to DI,
  UI, a user source or a production review implementation.
- `AnalysisMetadataRuleRunAdmission` is the internal one-target-per-request,
  MetadataRuleCandidates admission source. It accepts only an existing consent
  source key and asset ID, reads the genuine current generation, current
  approval head/receipt and true Active target, and derives one `WholeAsset`
  Grant with expiry capped by both durable scope expiry and five minutes. The
  derived read closes transaction, ContextUse and SpaceUse before the Grant
  store opens its own protected transaction.
  `EfAnalysisGrantPersistenceStore.CreateExecutionAsync` and
  `EfAnalysisGrantValidator.ValidateExecutionAsync` are internal diagnostic
  cores behind the unchanged public methods. A private create-only gate binds
  the exact request, fixed SpaceId and first data-root/database identities;
  transaction, authorization, ContextUse and SpaceUse close in original nested
  order, while validator enlisted transaction, SQLite transaction, connection,
  ContextUse and SpaceUse close in reverse order. Primary exceptions precede
  ordered close failures in the internal diagnostic result. Every cleanup entry
  retains its stage; when a cleanup exception is promoted because no business
  primary exists, the diagnostic also retains that primary stage.
  `Historical` is never `Ready`, and only a current `Valid` result can produce
  `Ready`. The source is NotWired and has no DI, Host, UI, job or artifact
  consumer.
- The `I0-CONSENT-INFRA15` 02 execution compiled the earlier admission source
  with SDK exit 0 and zero warnings/errors, but the required original test
  assembly was absent after the run. All 15 tests are NotRun with no TRX or
  fixture; the missing-assembly cause remains Unknown. Its `RESULT-01.json` is
  under
  `artifacts/evidence/i0-consent-infra15-execution-20261108-02/`, `21701` bytes
  with SHA-256
  `39F1F7DDC71056513CCCBD2516CD5E643BE064D7171B84581ED31FCECD78D870`.
  The later execution-diagnostic revision is included in the Job02/Manual
  production graph at admission pin `57260B` / `6798B173…`; it has not run.
- `AnalysisSpaceActivationLedgerCodec` defines a bounded canonical UTF-8
  external data form for first activation provenance. It binds one user scope,
  unique event IDs, one enrollment per space ID and the first descriptor digest,
  the
  first `RootClaimLeaseReference` root/claim/process-epoch provenance, canonical
  UTC and nonce, contiguous sequence, registry raw SHA/generation provenance,
  event digest and ledger digest. It is data only and performs no live
  verification.
- `AnalysisSourceGenerationPersistenceRow` and
  `AnalysisGrantPersistenceRowCodec.EncodeGeneration`/
  `DecodeGeneration` retain the
  per-space current source/restore/revocation generation separately from any
  historical grant.
- `AnalysisGenerationControlPersistenceRow` and
  `AnalysisGenerationControlPersistenceRowCodec` retain the complete
  Initialize/Advance acknowledgement: operation, kind, space, optional
  dimension and previous generation, required next generation, event binding,
  effect fingerprint and applied UTC. The optional previous generation is
  either wholly null or wholly present. Decode reconstructs through
  `AnalysisGenerationControlRecord.Restore` and does not create live authority
  or show that a boundary event was verified.
- `AnalysisSourceGenerationPersistenceConfiguration` maps the current
  generation row with `space_id` as its primary key.
  `AnalysisGenerationControlPersistenceConfiguration` maps the immutable
  operation ACK with `operation_id` as its primary key and explicitly names all
  payload columns. The current `MediaDesktopDbContext` applies both
  configurations, and the `20261108053000_I0AnalysisGenerationControl`
  migration and model-snapshot source define the two tables. These are current
  source declarations, not an executed migration or live-schema proof.
- The current production-compiled `EfAnalysisGenerationControlStore` is bound
  to one
  assigned `SpaceId` and requires the internal managed-space gate before any
  context is opened. It does not retain a raw
  `IDbContextFactory<MediaDesktopDbContext>` fallback. Each operation retains
  one gate-issued space use and one provider-owned context use across operation
  lookup, current-generation reads, boundary verification, the write
  transaction and cleanup. Find/Read fail closed without the gate; a foreign
  operation row is identified globally by `OperationId`/`SpaceId` projection
  before any payload decode and is Unknown rather than absent or found. A
  matching same-effect historical ACK replays before a new-write verifier is
  required. Initialize repeats the operation and current reads inside one
  transaction, requires a matching verifier result for a new operation, and
  writes the current generation plus immutable ACK together. Its first
  acknowledgement comes from the canonical row decode so nonzero-offset times
  have the same representation as historical replay. Only a returned commit
  produces `Initialized`; cancellation or any commit, transaction, context-use
  or space-use failure after commit starts is Unknown for same-ID
  reconciliation. Advance only replays an existing same-space operation. A new
  Advance returns Unknown because no real advance producer exists and therefore
  opens no transaction and writes nothing.
- `CurrentSpaceAnalysisGenerationBoundaryVerifier` is the current
  production-compiled
  Initialize verifier. It requires the exact retained managed-space use and
  calls the coordinator's read-only `ReadExistingAnalysisSpaceActivation`
  entry; it never creates, appends or rewrites activation provenance. It
  requires operation ID, event ID and `SpaceActivated` binding to agree, checks
  the same assigned space, current descriptor digest, retained lease root and
  descriptor, activation sequence and exact UTC instant, and accepts only the
  initial `source=0`, `restore=1`, `revocation=0` tuple. Its injected clock must
  not be earlier than the recorded event. It returns the complete request
  effect fingerprint only after those checks, has no production composition and
  grants no database or live-generation authority. Advance remains
  deliberately Unknown until a real producer-backed verifier exists.
- `AnalysisJobPersistenceRow` and `AnalysisJobPersistenceRowCodec` retain the
  complete request identity/effect binding, authority target and job/claim/
  selected-artifact state. Decode uses `AnalysisJobRequest.Restore`,
  `AnalysisJob.Restore`, `AnalysisAuthorizationBinding` and
  `AnalysisJobSnapshot`; it does not bypass the Domain state rules or recreate
  execution authority.
  `AnalysisJobPersistenceConfiguration` maps the complete row to
  `analysis_jobs`: `JobId` is primary, `RequestId` is globally unique, and
  `JobRevision` is the concurrency token. It also binds both intent and
  authorization space IDs, persists the complete target/effect tuple, converts
  stable enums and the `AnalysisInputDependency` flags to canonical lowercase
  strings, and checks hashes, revisions, claim-column grouping and
  selected-artifact state.
- `AnalysisJobTransitionPersistenceRow` preserves the intrinsic transition plus
  its full operation fingerprint, applied revision and typed result status.
  `AnalysisJobAcknowledgementPersistenceRow` can retain an exact immutable job
  snapshot JSON, UTF-8 byte count and full SHA-256 for idempotent original-ACK
  replay. Successful Publication ACKs additionally retain an immutable
  artifact-plus-publication envelope, rather than reading a later/current
  artifact to reconstruct history. Snapshot/publication JSON is canonical,
  rejects unknown members and is validated back through the same row codecs.
  Publication success is reconstructed through
  `AnalysisArtifactPublishResult.Completed`; failure uses
  `AnalysisArtifactPublishResult.Failed`, including the required typed reason.
  The ACK row digest includes `OperationId`; status-specific shape validation
  requires the expected snapshot/publication/selected artifact and typed reason
  fields instead of treating an enum/member name alone as success.
  Their configurations map `analysis_job_transitions` with `TransitionId` as
  primary and `(JobId, AppliedRevision)` unique, and
  `analysis_job_acknowledgements` with `OperationId` as primary. ACK `JobId`
  may be null for a real non-job acknowledgement; snapshot and publication
  JSON/byte-count/SHA columns are all-null or complete groups. Both historical
  child tables use `Restrict` job foreign keys and no cascade.
- The current
  `20261109160000_I0AnalysisJobPersistence` migration source and snapshot
  declare the same three tables. They are production-compiled, NotApplied,
  NotRun and NotWired: no EF model check, SQL, database write, DI, Host or
  product path has exercised them.
- `EfAnalysisJobStore` is the current source implementation of all nine
  `IAnalysisJobStore` entry points. `FindAsync`, `FindQueuedAsync` and
  `ReadInterruptedAsync` obtain one exact managed-space use and return decoded
  historical snapshots only. `ReadInterruptedAsync` probes with `LIMIT 513`;
  more than 512 matching rows returns the whole result as Unknown rather than a
  truncated list. `AcceptRequestAsync`, `ClaimNextAsync`, `RenewClaimAsync`,
  `StartAsync` and `ResumeInterruptedAsync` retain the same context and SQLite
  transaction through replay lookup, current grant/source validation,
  revision/claim CAS and job/transition/ACK mutation. Their bounded active-job
  selections use parameterized `FromSqlInterpolated` SQL, filter the active
  state before the limit, and order the stored full-precision UTC TEXT timestamp
  followed by `job_id`, avoiding provider-side `DateTimeOffset` ordering.
  Failure ACKs may legitimately have no snapshot: an exact retry can replay the
  stored failure result/reason, while a changed same-ID payload is detected as a
  conflict; without a snapshot it cannot distinguish that conflict as a
  specific binding conflict.
  `ApplyControlTransitionAsync` applies stop/recovery transitions only after an
  independent `IAnalysisJobControlAuthorityGate` verifies the exact operation.
  The default `MissingAnalysisJobControlAuthorityGate` returns Unknown and
  writes nothing. This is compiled interface coverage only: the three files
  `EfAnalysisJobStore.cs` (`29592B` / `33BEE0FD…`),
  `EfAnalysisJobStore.Writes.cs` (`76253B` / `D9B82429…`) and
  `AnalysisJobControlAuthorityGate.cs` (`3076B` / `1E6A9F46…`) are
  production-compiled/NotRun/NotWired, and the migration remains unapplied.
  There is no full `IAnalysisArtifactStore`, `ChangeStateAsync`,
  scheduler/worker/claim loop, production DI, Host or product consumer here.
  The bounded internal publication-plus-Complete source seam is documented
  below and is production-compiled/NotRun/NotWired.
  The parameterized SQL translation, UTC round-trip and SQLite ordering are
  source-reviewed but have not been executed.

### Artifact persistence and atomic publication seam

`AnalysisArtifactPersistenceConfiguration.cs` is a dormant explicit-install
source for the three existing Artifact rows. Its installer is
`ApplyAnalysisArtifactPersistenceConfiguration(ModelBuilder)`, with one
`IEntityTypeConfiguration` for each table:

- `analysis_artifacts`: `ArtifactId` primary key, `ArtifactRevision`
  concurrency token, typed enum and hash checks, creator-job and optional
  supersedes relationships, both `Restrict`.
- `analysis_artifact_publications`: one row per `ArtifactId`; the complete
  `PublicationKeyFingerprint` is unique. The complete scalar tuple
  (intent fingerprint, schema key/version, kind, payload hash, canonical parent
  list and supersedes ID) is also unique: separate partial indexes cover
  `SupersedesArtifactId IS NULL` and `IS NOT NULL` so SQLite's nullable-unique
  behavior cannot admit the same logical tuple twice. Creator-job and artifact
  relationships remain `Restrict`.
- `analysis_artifact_selections`: one row per `JobId`, with non-unique
  artifact and intent/kind lookup indexes. It deliberately does not impose
  whole-intent, lineage or cross-job uniqueness on selections.

The configuration is not applied by `MediaDesktopDbContext`, has no
`OnModelCreating`/DbSet/DI registration, migration or snapshot entry, and is
not active on the current schema. The job-store partial
`EfAnalysisJobStore.ArtifactPublication.cs` provides the bounded internal
`PublishAndCompleteAsync(AnalysisArtifactPublicationRequest,
CancellationToken)` seam over these rows. It reuses the existing retained
space/context/transaction, Grant and Manual readers, current job CAS/claim/lease
checks, row codecs and final acknowledgement save. Missing Artifact or Manual
models produce unavailable/Unknown without mutation. The full
`IAnalysisArtifactStore`, `ChangeStateAsync`, migrations, SQL behavior and
atomicity acceptance remain outside this source checkpoint.

The separate foreign keys establish row existence only. They do not by
themselves prove that a publication's `CreatorJobId` equals its artifact's
creator, or that a selection row's artifact, kind and intent fingerprint agree
with the completed job's selected artifact. Those correlations remain explicit
codec and same-transaction duties: publication decode compares the stored
artifact/creator tuple, the publication path rejects an existing selection and
resolves the exact tuple/artifact, and inconsistent or ambiguous rows return
typed Unknown/Conflict without a partial write.

#### Published artifact read source seam

`EfAnalysisJobStore.PublishedArtifact.cs` defines the internal
`FindPublishedAsync(AnalysisAuthorizedArtifactLookupRequest, CancellationToken)`
seam returning `AnalysisArtifactReadResult`. It acquires one retained
space/context and opens one deferred Serializable
SQLite read transaction, then uses the existing Grant validator, Manual reader
and Artifact row codecs. It queries both the complete scalar publication tuple
and its key fingerprint, requires both to resolve to one matching
artifact/publication/selection relationship, checks the current target,
authorization and Manual fingerprints, and returns `Unknown` for missing or
inconsistent model/row data rather than treating it as `NotFound`.
Validation of the creator relationship also requires the creator job's
`UpdatedAtUtc` and its sole selection's `SelectedAtUtc` to equal the publication
timestamp; after the read, work-end and final trusted-clock checks reject
invalid or expired authority.

Only `Found` carries a publication, and only for a Fresh, current, authorized
artifact. `Stale`, `Unauthorized` and `NotFound` are distinct typed outcomes;
`Unknown` covers missing model/provider, malformed or ambiguous rows, and read
or cleanup uncertainty. The method performs no write, acknowledgement or state
mutation. It does not implement the full store interface and is not registered
by `MediaDesktopDbContext` or DI.

The fixed `EfAnalysisJobStore.PublishedArtifact.cs` input (`31149B` /
`DE99A885…`)
completed a three-library production `dotnet build` under binding
`824FED96…`.
Actual SDK PID `53524` and all six recorded SDK/resource/controller/entry/
caller/tool layers exited 0, with 0 warnings and 0 errors. The production
input post matched all 9,384 bound inputs with 0 changes, 0 owned runs and
0 pending writes. The emitted Infrastructure DLL is `4386304B` /
`CD80EAF9…`. The production execution receipt is `B17469C6…`; the resource
and controller receipts are `11423C95…` and `A8B573AC…`. These runtime
receipts are local and are not included in a fresh clone; independent terminal
review is separate from this production execution receipt.

The build used this README at the execution pin `67482B` / `46BB3654…` and the
Application Analysis README at `84232B` / `15BA329B…`; these post-run
documentation edits are not part of the tested input. This is production
build/fullpost evidence only. SQL execution, read snapshot/locking semantics,
concurrency, cancellation, cleanup faults, EF model/schema execution,
migration, DI/Host/UI and real readback remain unverified.
`CompilerInvocationObserved` remains `Unknown` and the product assembly was not
loaded. The Artifact mapping remains dormant and Artifact/Manual remain
unregistered and NotWired. The 44-method / 76-case Artifact publication test
definition set (`7EC2FA6D…`) remains NotCompiled/NotRun, and the original
unapproved 32-case input remains unchanged.

Separately, the preceding publication source/configuration set completed a
production-only compile on 2026-11-14. Binding `AA319E64` used SDK PID `59520`;
all layers exited 0, all 9,385 inputs matched after the run, 0 warnings/errors
were reported, and the actual Infrastructure DLL is `4360704` bytes with SHA-256
`F85C1FEBA8680C5C1C40BBA101AAFA5A0A454F9B26D3429BBB24AB20E034F86F`.
The local resource receipt is `C101ECB7…`; the controller's terminal receipt is
`083A99F3…`. These local runtime artifacts are not included in a fresh clone,
and the primary reviewer's later independent compile review is separate.
The fixed local `RESULT-01.json` summary is `FB181B80…`. The bound build used
historical documentation pins with App README `C0B7911D…` and this
Infrastructure README `F135E911…`; these post-run edits are not part of that
tested input.

For a Publication operation, the pre-replay model-metadata guard checks the Job
ACK and Job model rows before the first historical query. Exact ACK replay
therefore does not require dormant Artifact/Manual models. A fresh publication
still requires those models before current authorization, Manual, lineage and
mutation work. Artifact and Manual remain unregistered with no migration/snapshot
or DI.

This is compile-only evidence. The 36 new publication test definitions remain
NotCompiled/NotRun. The new files and this README differ from the original
unapproved 32-case execution input, which must be freshly rebound if later
authorized. No EF model/schema check, SQL/database execution, atomicity,
rollback, restart, Host or product behavior was exercised, and
`CompilerInvocationObserved` remains Unknown.

- `AnalysisArtifactPersistenceRow` retains the complete machine intent, schema,
  canonical payload, payload byte count/hash, sorted parent lineage,
  supersession, state/revision and invalidating reason. Decode calls only the
  public `AnalysisArtifactDraft`, `AnalysisArtifact.Create`, `MarkStale` and
  `Invalidate` API. Encode requires the exact observed target used by the
  publication operation because `AnalysisIntentIdentity` intentionally omits
  lifecycle and non-consumed version dimensions.
- `AnalysisArtifactPublicationPersistenceRow` stores the complete publication
  tuple, manual-state fingerprint, full publication key/hash and historical
  creator job. `AnalysisArtifactSelectionPersistenceRow` separately records the
  selected job, allowing a reused cross-job tuple to keep its original creator.
- `AnalysisManualHeadPersistenceRow` and
  `AnalysisManualRevisionPersistenceRow` keep manual head/revisions separate
  from machine artifacts. Decode validates the canonical value byte count/hash
  and reconstructs through `AnalysisManualRevision.Create`.
- `AnalysisManualPersistenceConfiguration.cs` is a dormant source mapping and is
  deliberately not registered by `MediaDesktopDbContext`. It maps
  `analysis_manual_heads` with the complete typed locator scope as primary key
  and `Revision` as a concurrency token. `analysis_manual_revisions` uses
  `RevisionId` as primary key and has a unique scope-plus-revision identity.
  Both the head-to-revision and optional supersedes links are `Restrict`; no
  cascade is configured. Every target, canonical-value byte count/hash,
  revision kind, UTC creation time and `ExcludesMachineResult` field is mapped.
  This mapping is production-compiled/NotRegistered/NotRun, with no migration or
  snapshot entry and no DI activation.
- `AnalysisManualTransactionReader` is a borrowed same-context read core with
  typed `Found`, `KnownAbsent`, `ModelUnavailable` and `TransactionMismatch`
  results. Its consumable entries are `CheckModel`, `ReadHeadAsync`,
  `ReadHistoryAsync`, `FindRevisionAsync` and `ReadStateAsync`; the last returns
  the head, complete ordered revision history and canonical manual-state
  fingerprint. Every data entry checks both Manual row types through
  `context.Model.FindEntityType` before any `Set`, and requires the caller's
  passed `IDbContextTransaction` to match the context's current underlying
  transaction. The reader opens, owns, commits and disposes no resources. Its
  `analysis.manual.transaction_mismatch` and
  `analysis.manual.model_unavailable` outcomes are explicit. Scope reads return
  absence only for a verified empty head/history pair; `FindRevisionAsync` has
  its own independent no-ID absence status. Malformed or incomplete history
  fails closed. An
  empty scope returns `KnownAbsent` from the head/history entries and a
  `Found` state containing a null head, empty history and the canonical empty
  manual-state fingerprint.
- `EfAnalysisManualRevisionStore` and its Writes partial implement the three
  `IAnalysisManualRevisionStore` methods: `ReadAsync`, `ReadHeadAsync` and
  `AppendIfHeadAsync`. The final dormant source pins are Store `17981B` /
  `5517CE102BA1BA539C2177ED65BA5475BC3AFC0AF0577EDC291BFF3596F83A40`,
  Writes `23134B` /
  `3C60A962C1F82F5E48762E624A54AB1CE04E08AC95350F5729D7FF38A033B62D`,
  and append gate `2740B` /
  `0B0C0F0C3C5290C121A4CF52B009F01B8DF944C8C4E23A491EB35E9F2B042ADA`.
  Primary final source review PASS applies to those three source files only; it
  is not itself a compile, test, SQL, runtime, registration or product
  acceptance; the later production compile is recorded above. The source
  checks the dormant model before opening its transaction, and uses the
  borrowed reader for head/history/history-ID reads. Scope reads return empty
  only after a verified no-head/no-history result; the Store's missing
  `RevisionId` lookup remains independently KnownAbsent. An append performs
  exact historical revision replay before requiring the dedicated one-shot
  append authority, then requires the exact expected head revision/ID. When
  `SupersedesRevisionId` is provided, its predecessor must be in the same scope;
  a null `SupersedesRevisionId` is allowed. The revision and head are then
  changed together.
  The default `MissingAnalysisManualAppendAuthorityGate` returns Unknown and
  writes nothing. The current `EfAnalysisManualRevisionStore.Writes.cs` contains
  the intended success write, head CAS and atomic revision+head commit paths,
  but they are **DeferredUntilMappingRegistered**: none has run or can become
  live until the mapping, migration and injectable boundaries are registered.
  An unknown commit must not be retried by inventing a new operation identity.
  The Store, Writes and gate are
  production-compiled/NotRun/NotRegistered/NotWired.
  On the first actual cleanup failure, its existing reason code can be
  preserved, and a Read that has not yet entered the blocked state can carry
  the real `InnerException`. A first cleanup-only failure can also use
  `analysis.manual.cleanup_unknown`. The first failure and retained chain remain
  internal under the same Store lock. Subsequent calls to the three blocked
  entry points, `ReadAsync`, `ReadHeadAsync` and `AppendIfHeadAsync`, always
  return the fixed public `analysis.manual.cleanup_unknown`; those later blocked
  results expose no prior diagnostic, `InnerException` or data. The Store
  instance still retains the exact unresolved resources. A future real owner
  must hold this same Store instance and chain and connect an explicit
  disposition path before activation. No Host or recovery path is connected,
  and automatic cleanup or recovery is not promised.
- The final `AnalysisManualRevisionStorePersistenceTests.cs` definition is
  `39391B` /
  `1EEEC22085AC6E1FB0A6A5E9A17FDBBE901D1757852EFDC1B50A5FB7A8722ACB`
  with 11 Facts. It remains NotCompiled/NotRun with no TRX. Primary limited
  static review PASS covers that exact definition only, none of the definitions
  is a passed test, and no behavior is claimed. Successful
  granted-authority append, successful revision+head CAS/atomicity/database
  constraints and Unknown-commit retry remain DeferredUntilMappingRegistered.
  The tests preserve the distinction between structural
  `AnalysisPersistenceRowException` failures and codec/Domain
  `AnalysisContractException` failures; Store reads use the separate
  `AnalysisManualRevisionStoreException`. An initial actual failure can preserve
  its existing reason, and an unblocked Read may carry the real `InnerException`.
  A first cleanup-only failure may also use `analysis.manual.cleanup_unknown`;
  later blocked calls to the three entry points always use that fixed code
  without old diagnostic, `InnerException` or data.
- No Context, migration, snapshot, Grant, Job or pending Infra32 input is
  changed by this dormant source.

All rows carry their own `SchemaVersion = 1`; unknown row schema versions are
rejected. Artifact output-schema validity follows the current public Domain
draft contract (positive schema version and non-empty schema key); there is no
separate output-schema registry in this source. Encode and Decode normalize
every legal typed `DateTimeOffset` to the same UTC instant; optional null remains
null and default timestamps are rejected.

Malformed persisted shapes, invalid row enums/GUIDs, non-canonical JSON,
mismatched byte counts/full SHA-256 values, partial claims, inconsistent artifact
states and mismatched tuples fail closed through
`AnalysisPersistenceRowException`. Reconstructing a typed Domain/App value may
also expose that value's own `AnalysisContractException`; these row and Domain
contract failures remain distinct rather than being presented as one unified
exception framework. No failure substitutes a default Queued, Success, Fresh or
empty-head value.

## Future existing-context integration

The eventual integration owner must make a separate, explicitly scoped change
to the current shared files:

1. The current source has applied the generation, grant, grant-revocation ACK,
   consent-source and job/transition/ACK entity configurations in
   `apps/media-desktop/src/TraceFold.Media.Infrastructure/Persistence/MediaDesktopDbContext.cs`;
   the later grant/ACK increment has standalone compile and EF model-check
   evidence, but still requires an integrated runtime/database proof before its
   mappings are used.
2. Add uniqueness/CAS constraints and owned relationships in the existing EF
   model for the remaining artifact rows and the complete artifact publication
   tuple. Request/job/transition IDs and the job revision CAS are declared by
   the job configurations; Manual head/revision IDs, scope uniqueness and the
   head revision concurrency boundary are declared by the dormant Manual
   configurations. Include a unique generation-control operation ID and one
   current-generation row per space. Do not make full intent unique for the job
   lifetime.
3. The job mapping, migration source and snapshot are production-compiled but
   not applied or model-checked. Later migration work must preserve the existing
   `Restrict` historical job relationships rather than introducing cascades.
   The Manual mappings remain unregistered and have no migration/snapshot.
4. Wire the existing store sources to the Application persistence interfaces
   inside the existing Infrastructure composition. Registration belongs in the
   current DI owner, not this directory.
5. Perform all current grant/source/restore/lifecycle checks and artifact/
   complete or request/claim/transition writes inside protected EF
   transactions. Generation-control operation lookup and a matching Verified
   boundary receipt happen before the write transaction. After verification,
   the implementation re-reads operation/current inside one protected
   transaction; current-generation insert/CAS and the corresponding immutable
   ACK row write are committed atomically. Boundary verification is not part of
   the database transaction, and row codecs do not claim atomicity or
   verification.
6. Apply grant revocation with the exact expected/next generation CAS and
   insert the immutable revoke ACK in the same protected transaction. A future
   production binding must prove the exact live space lease and database
   identity; a Guid partition is not sufficient authority.

No job/transition/ACK relationship to `MediaAssetRow` is configured yet. A
future mapping must decide that FK/delete behavior and indexes explicitly; this
source intentionally does not edit that shared row. The only current job FKs
are transition/ACK to `analysis_jobs`, both `Restrict`.

## External space activation ledger

The activation ledger codec is not an EF row and this directory contains no path
or file writer. A separate source-only
`JsonRootClaimCoordinator.AnalysisActivation.cs` (`26076B`, `9412…`) now defines
a dedicated fixed-sidecar publication path and a read-only existing-history
entry. Its short synchronous publication
uses the same namespace and requires Active Ready state with a known leaf-2
target; only a new file may be created, flushed and non-overwritten. Existing
old validation bytes may be replaced, unknown pending state remains pending, and
D2 history is not overwritten. The source is NotCompiled/NotRun, has no product
caller and grants no authority.

`ReadExistingAnalysisSpaceActivation` uses the same genuine retained managed
lease, coordinator lock and short registry lock as publication, but performs no
Ensure/Append/CreateEmpty, nonce/UTC minting, file write or provenance update.
It requires the current Active Registered Ready owner and current
root/descriptor/ownership/namespace/user scope, then reads only the fixed
regular non-reparse leaf `analysis-space-activation-ledger.json`, the same
canonical target used by the retained producer. There is no fallback or second
read path. A genuinely missing HResult-2 leaf or a valid ledger with no event
for the current SpaceId returns typed `KnownAbsent`; a matching descriptor
returns the immutable first historical event as `Found`; malformed bytes,
descriptor conflict, HResult-3 and other I/O/guard uncertainty fail closed
rather than becoming absent.

`CurrentSpaceAnalysisGenerationBoundaryVerifier` is the current read-only
consumer of this entry for Generation Initialize. It passes the exact retained
managed lease through, compares the returned first event with the request
operation/event binding and retained space descriptor facts, and uses a
trusted clock to reject an event later than verification. The historical event
root is not compared to the mutable current D2 root; the reader separately
proves the current live lease/root/Ready/ownership/descriptor/UserScope state.
The verifier has no Ensure or second-read fallback and is production-compiled
but NotRun.

Encode/decode is restricted to canonical UTF-8 JSON with bounded byte and event
counts, exact known properties, canonical GUID/SHA/nonce/UTC forms, contiguous
sequences and duplicate identity rejection. Decode failure raises a typed ledger
exception and never becomes an empty ledger. Decode requires an explicit
expected caller user scope and compares it ordinally with the ledger's
self-declared scope before returning data; it does not read the system
environment or prove access. The codec permits up to 4 MiB, but the existing
`SpaceMetadataPublication` replacement path independently limits both old and
new bytes to 1 MiB; oversize input is rejected and that stricter limit must not
be bypassed.

Pure append binds a candidate to the ledger's exact user scope. An existing
event ID must match the complete immutable candidate—including descriptor,
root, claim, process epoch, UTC, nonce and registry provenance—or it is a
conflict. A different event ID for an already-enrolled space with the same
descriptor replays the original event and preserves first root/claim/epoch
provenance; a different descriptor for that space is a conflict. A later root
change for the same space/descriptor therefore replays history, while a
different space remains isolated.
Registry raw SHA/generation are provenance only and are not compared with live
registry state.

Production publication remains separate: a future caller/authority and runtime
proof must bind the source-only sidecar path to the exact live user scope and
space lease, retain the retained-use lifecycle through the short synchronous
publication, and verify the resulting bytes. This codec itself does not keep a
lease alive, create a short lock, inspect paths, read a clock or grant
authority.

## Known unknowns

- The EF entity configurations, Generation migration/snapshot source and the
  Generation integrated build/model diff exist. The Grant migration/snapshot
  source also exists and is covered by the original `52625→f613ba` library run
  and separate `1b879a`/`34159` EF model check. No executed migration,
  live-table, SQL CAS or authority evidence exists.
- Source implementations exist for the generation-control, grant, job and
  manual stores, including their current gate/reader seams, but none is
  registered in production DI or accepted by runtime/SQL execution here. The
  Job store and the manual model/Store/Writes/gate are
  production-compiled/NotRun; Manual remains NotRegistered/NotWired. An
  Artifact store port remains absent, while the new dormant Artifact mapping
  and bounded publication partial are production-compiled/NotRun/NotWired and
  remain unregistered. A proven production
  grant/source-generation or append-authority provider, worker, scheduler and
  product DI/composition do not exist yet.
- Original-ACK snapshot JSON is a versioned immutable data form, not a claim
  that SQL replay/duplicate races are implemented.
- The generation-control operation ACK/current generation mappings compile and
  match the EF model snapshot, but have not been applied to a database or
  exercised by SQL CAS/atomic-commit tests. The store remains unregistered in
  DI. Its primary keys and column names are source declarations only, not
  live-schema evidence.
- Grant configuration is applied in current source. The internal grant query
  source is compiled by the `7057` Grant production library build (six expected
  PE types), but its behavior has not been run and it remains unregistered.
  Codec-decoded reads remain historical evidence and grant no live capability.
  The earlier complete store/Create/Revoke source point was covered by the
  `E5F-02` production compile and passive PE metadata. The current
  consent-consuming Store/Writes revision is production-compiled/NotRun/NotWired;
  no transaction behavior has run and no gate provider is registered.
- Grant revoke ACK configuration is applied in current source, and its
  row/codec is covered by the Grant library and EF model-check evidence. The
  write source now defines the expected-tuple CAS, original-row CAS,
  grant-plus-ACK transaction and historical replay branches. The write source is
  production-compiled by `E5F-02`/`3BBA`, but none of those branches has been
  executed against SQL and no authority result exists.
- The current consent-consuming `EfAnalysisGrantValidator` is
  production-compiled/NotRun/NotWired; its earlier version was production-compiled by
  1BA3. It is not registered in production DI and has not opened or queried a
  real database or acquired a real managed-space lease. Its deferred Serializable
  single-read snapshot, source-head/receipt checks, shared target evidence and
  post-release clock/dual-expiry result remain unexecuted. No
  source/restore/revocation authorization producer is defined. Ordinary
  metadata edits do not automatically advance `SourceRevision`; a real producer
  and any resulting authority path remain a future separately scoped contract.
- The metadata-rule run admission and its internal execution-diagnostic seams
  were modified after the 02 production compiler pass but are included in the
  later Job02/Manual production graph at admission pin `57260B` /
  `6798B173…`; they remain NotRun/NotWired. The 02 test attempt stopped because
  the required original DLL was absent; all 15 tests remain NotRun. No threshold, grant
  issuance, SQL transaction, validator current-read, Host/UI, job or artifact
  behavior is proved by the compiler result.
- The Application consent-source contracts/rules compile in the 06 graph and
  their eight pure App cases passed 8/8 with no skipped or additional cases.
  The separate source-head/approval receipt persistence is
  production-compiled/NotRun/NotWired; no Infrastructure consumer,
  current-source binding service, production gate, DI registration or real user
  confirmation UI is wired. Compilation does not establish approval or live
  authorization.
- The 02 consent persistence rows/configuration/Context mapping,
  `20261108150000_I0AnalysisConsentSource` migration source and snapshot remain
  production-compiled/NotRun/NotWired. The current Grant-consumer Coordinator
  revision is production-compiled/NotRun/NotWired. The migration is not applied, no SQL
  has executed, confirmation does not create a grant, and no real consent or
  authorization is established.
- Space activation ledger codec/data are compiled by the `20069→17620b` source
  binding but have not been run; all five Infrastructure.Tests definitions are
  NotRun. The retained publication source was subsequently included by the
  `E5F-02`/`3BBA` production compiles, and the 21FF production compile covered
  the read-only entry. That read-only entry remains NotRun. The space-bound
  Generation store and current-space verifier are production-compiled but
  NotRun. The verifier now consumes the compiled existing-history entry, but
  neither consumer has a product caller, default composition or authority. No
  live lease validation or restore/source/revocation replay producer exists
  here.
- The current generation store requires an assigned `SpaceId` plus the internal
  managed-space gate for every operation; the partition is not treated as a
  standalone capability. The existing gate source is compile-covered by
  `3BBA`, but it remains NotRun, unregistered and has no default success path.
  Its context/connection binding and unknown-close retention are source-only;
  no failure cleanup has been executed. The updated Generation store and
  boundary verifier are production-compiled but NotRun, have no production
  composition and no actual live lease, database identity, SQL transaction or
  commit result is verified. The source intentionally exposes no new advance
  producer or CAS path until that authority exists. A same-space historical ACK
  replay runs before a new-write verifier is required.
- Current authorization and restore/revocation generation checks remain store
  transaction responsibilities; row round-trip never restores a historical
  grant or claim as usable authority.
- No external-content lease, real filesystem/content adapter, database,
  SQLite/Infra.Tests execution, product UI, model inference or release work is
  included.
- The 08 production binding covers the six original row/codec `.cs` files in
  this directory. The 71977 pre-wiring binding covers the later
  `AnalysisGenerationControlPersistenceRow.cs`,
  `EfAnalysisGenerationControlStore.cs` and Generation configuration sources.
  The 36412/3DC54 result covers the earlier Generation Context/migration/
  snapshot version only. The later Grant/ACK Context/migration/snapshot source
  is separately covered by the `52625→f613ba` library and `1b879a`/`34159`
  model checks; no migration execution, live SQL or store authority result
  includes it.

The first future pure counterexample set should include an unrevoked grant with
`RevokedAtUtc = null` preserving null, equivalent nonzero-offset and `Z`
`DateTimeOffset` values encoding to the same stored UTC row/digest and decoding
to the same instant, a revoked grant with a legal UTC-normalized timestamp
decoding successfully, and a non-null default timestamp failing closed. ACK
cases must also prove that changing `OperationId`, family, status, selected job,
or publication tuple breaks the immutable row digest but does not change stored
original payload bytes. These checks remain static design notes until a
separately authorized test scope exists.

Generation-control ACK checks must additionally cover Initialize with null
dimension/previous generation, Advance with a complete previous generation,
partial previous-generation columns failing closed, and changes to operation,
kind, space, optional dimension/previous, next generation, event binding, effect
fingerprint or applied UTC breaking the row digest. Equivalent nonzero-offset
and `Z` timestamps must encode and decode to the same UTC instant.

A later mapped/store test must separately cover stored-operation replay before
verification, conflict/Unknown lookup, absent/malformed/unmapped-table failure,
missing/non-Verified/fingerprint-mismatched boundary verification, Initialize
known-absence, Advance exact-tuple CAS with exactly one affected row, ACK/current
atomic commit, cancellation, and commit-unknown behavior without blind retry.
These are requirements for future execution, not results claimed here.

A later mapping test must first compare the two configuration sources against
every row property, enum/nullability conversion, UTC timestamp, schema, digest
column and primary key. It must then apply them only inside an explicitly
migrated test model; the current files do not activate the model by themselves.
