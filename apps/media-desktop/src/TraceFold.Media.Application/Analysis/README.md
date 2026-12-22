# Analysis contracts and first processor

Status: **Source implemented / generation-control 15-case App contracts passed
on 2026-11-08 / grant replay 10-case App contracts passed on 2026-11-08 / the
separate prior-point 104-case App3 contracts passed on 2026-11-01 /
generation-control EF model source compiled and passed an EF
10.0.11 model-versus-snapshot check for that generation-only point / later
grant and revoke-ACK model source compiled and passed its final EF 10.0.11
model-versus-snapshot check / grant write source compiled in the production
`-02` graph and again through the 3BBA integration / read-only Activation entry
compiled by 21FF / the later space-bound generation store, current-space
activation verifier and grant validator were production-compiled by
`1BA3AC15` with actual DLL/PE `45C40545`, 0 warnings and 0 errors / their
behavior remains NotRun / migration execution, SQL CAS, live authority,
production DI and product integration NotRun / the new consent-source
contracts, canonical identities and pure rules are Compiled, with eight pure
App rule cases passed 8/8 and no skipped or additional cases, while integration
remains NotWired / the new consent persistence rows, configuration, coordinator,
DbContext mapping, `20261108150000_I0AnalysisConsentSource` migration source and
snapshot were production-compiled by the 02 build, but remain NotRun/NotWired
and the migration is not applied / the subsequent Grant-consumer revision of
`EfAnalysisGrantPersistenceStore.Writes.cs`, `EfAnalysisGrantPersistenceStore.cs`,
`EfAnalysisGrantValidator.cs` and `EfAnalysisConsentSourceCoordinator.cs` is
production-compiled/NotRun/NotWired. The later job-persistence configuration,
Context mapping, migration/snapshot and `AnalysisGrantTransactionValidator`
refactor are production-compiled/NotRun/NotWired. The current
`EfAnalysisJobStore` nine-method source is also
production-compiled/NotRun/NotWired, with pins
`33BEE0FD…` (`29592B`), `D9B82429…` (`76253B`) and `1E6A9F46…` (`3076B`);
its migration is not applied**. These App contract runs are independent
results;
the 15-case and 10-case runs did not rerun the earlier 104 cases. This is not
complete I0 or I1. The trusted consent command contracts and internal
persistence service were production-compiled by original runtime handle `29156`
with 0 warnings/0 errors, and passed passive PE checks for 10 types, 30 methods,
2 enums and 8 constants. Runtime behavior remains NotRun/NotWired; the service
still requires an injected trusted review dialog and production composition.
The earlier internal metadata-rule run admission was compiled by the 02 build,
and its later execution-diagnostic revision is included in the later
Job02/Manual production graph at pin `57260B` / `6798B173…`. Its behavior
remains NotRun/NotWired; the required original test assembly was absent and all
15 prior tests remain NotRun.

## Verification

### Generation-control result

The focused run on 2026-11-08 selected exactly
[AnalysisSourceGenerationContractTests.cs](../../../tests/TraceFold.Media.Application.Tests/Analysis/AnalysisSourceGenerationContractTests.cs).
Its single class declared 15 cases across 11 methods. The TRX reported 15 unique
definitions, 15 unique result rows and 15 unique entries, all passing, with zero
failed or skipped cases. The optional local result file is `10344` bytes with
SHA-256
`82F3B06A25F671ED9C97343A6C096F5604D64AF1C7934761D62929DBB5A1E8FD`;
the TRX is `26549` bytes with SHA-256
`396565EE45A246ADBB4D47471CB6C74EBA9AFDD9D90EBA844C368CCFB742E21B`.
The original run handle `30871` reached terminal/full-post as `4009b5` with zero
owned runs. These files are optional local verification artifacts, not tracked
files or public navigation.

This result covers only the pure generation-control contracts. It does not
validate the existing but unwired EF generation-control store source, production
Context mapping or migration, DI activation, a trusted active-space/restore
verifier, SQLite CAS/atomic commit, live authority or any product path.

### Generation-control production-model check

The current Infrastructure source applies the two generation-control entity
configurations in the existing `MediaDesktopDbContext` and includes the
hand-authored two-table
`20261108053000_I0AnalysisGenerationControl` migration plus model-snapshot
source. The integrated production model compiled under original handle
`36412`; its compile RESULT is `8896` bytes with SHA-256
`096421B5506B55F039980283DA477962C26D1D8B9AE060A509D38658789BD845`.
The EF Core 10.0.11 model-versus-snapshot check exited 0 with original terminal
receipt `d462c9`, result identifier prefix `3DC54DB` and `26840` bytes, and no
pending model changes. Twelve possible design-time database, WAL and SHM files
were absent at four observed locations.

This is compile and design-time model validation only. The migration was not
applied to a database, and no SQL execution, CAS/atomic-commit behavior, live
generation authority, production DI registration or product behavior is
validated.

The later grant persistence model is separate from that check. The current
Infrastructure source applies `AnalysisGrantPersistenceConfiguration` and
`AnalysisGrantRevokeAckPersistenceConfiguration` to the existing
`MediaDesktopDbContext`, and includes the
`20261108061000_I0AnalysisGrantPersistence` migration/snapshot source for
`analysis_grants` and `analysis_grant_revoke_acks`. It was compiled separately
under original handle `52625`, which reached terminal/full-post as `f613ba`
with exit 0; the earlier `36412` / `3DC54DB` check did not include this grant
model. The compile RESULT is `9970` bytes with SHA-256
`7057A249552D97BE902492F2DB7E735C4D34051C347AF2D0BED853F11C05761B`;
the production result contains six emitted grant persistence types, and
`C52E` is the actual Infrastructure DLL SHA-256 prefix.

The final EF Core 10.0.11 model-versus-snapshot check for this grant version
used original direct terminal receipt/chunk `1b879a` with no session handle and
returned tool 0 with `No changes` and RESULT
`34159` bytes / SHA-256
`686929CB0FD783D94BFE4D0E886CC3619BF2FF4BD317CBC2E991252F528FFF1B`.
Twelve possible design-time database, WAL and SHM files were absent both before
and after at the observed locations, and the environment-change list was empty.
This validates compile plus model/snapshot consistency only. The grant migration
was not applied, and no SQL CAS, real grant issuance/revocation authority,
production DI or product behavior is validated. The earlier `36412` /
`3DC54DB` model result remains generation-control-only.

### Grant persistence production compile

The later production `-02` graph compiled the grant write source. Original
merged handle `55709` reached terminal receipt `19eaf1` with exit 0 and zero
owned runs. The RESULT is `15640` bytes with SHA-256
`F5BE47BE648F6BB09D1F87734C20CF8F2025DD8F987D78AD4F28CF3454C2BB63`;
the actual Infrastructure DLL is `3746304` bytes with SHA-256
`94667BFB03DBE63EC6A55ADFB75754F35BC7E1200404CF37835856DD8E72836B`.
Its metadata contains the real Create, Revoke and Ensure MethodDefs plus both
internal gate and gate-result type families.

This is a production compile result only. The grant store is not mounted in
production DI, and no real database SQL, CAS, ledger I/O, authority, migration
or product behavior is validated.

The final 3BBA integration compiled the same grant persistence implementation
again. Original handle `21176` reached terminal receipt `3250bb` with tool
result 0. Its RESULT is `15881` bytes with SHA-256
`CD890DF24EC4606A5199AE0B683DE6C1FACE5D251784762A33E8F9167CE17E6D`;
the actual Infrastructure DLL is `3768832` bytes with SHA-256
`219C922EFD90148681EB3243FBC0A235D02107717E3841F0FD6E335BBA10D56F`.
The compiled metadata contains the real `SpaceGate`, `ContextUse`,
`OwnsManagedBinding` and store MethodDefs. This remains compile-only evidence:
it does not establish behavior, production DI, real authority, ledger I/O, SQL
execution or Host close behavior.

The 21FF production compile covered the read-only Analysis Space-activation
entry. Original handle `69544` reached terminal receipt `31567b` with tool
result 0 and zero owned runs. The RESULT is `14841` bytes with SHA-256
`2B56C3A516E975EDF15938161A72F24291BEFD8542D65537FCCD08EF3C89DFF5`;
the actual Infrastructure DLL is `3776512` bytes with SHA-256
`814783C5103449AD09431941E3719760D1612D3BED47A125E2872CFC2C672012`.
Metadata contains the outer read and Ensure MethodDefs plus three read-result
types. This is compile only: no actual activation read, ledger I/O,
authorization, Initializer, SQL execution or production mounting is validated.

### Generation store, verifier and grant-validator production compile

On 2026-11-08 the current `EfAnalysisGenerationControlStore`,
`CurrentSpaceAnalysisGenerationBoundaryVerifier` and `EfAnalysisGrantValidator`
were compiled in the production Infrastructure graph. Original handle `56861`
reached terminal/full-post with tool result 0. The RESULT is
`1BA3AC154FF58AF15EBF0DF9F2731356B9A3EE5A3B177D0C55C62025C86D15E6`;
the actual Infrastructure DLL/PE is `3799040` bytes with SHA-256
`45C40545CD70E99B3FE77F8BE853B53DDA4F5CE53EF8055F363396F15D9631F1`.
The build reported 0 warnings and 0 errors, and passive PE inspection found the
three expected types and their public store/validator or internal verifier
methods.

This is production compilation and passive metadata only. No SQL/EF execution,
migration, real managed-space lease, production DI, Host/UI invocation or
behavior was exercised. The source remains NotRun and grants no live authority.

### Repaired production and original Infrastructure.Tests build

The subsequent 06 build of the repaired production sources and the original
Infrastructure.Tests project reached actual SDK exit 0 with 0 warnings and 0
errors. The recorded post did not confirm the required original test assembly
at the bound output location; the cause is Unknown, so validation stopped
without diagnosing or retrying the DLL. All three owned Gate Facts remain
NotRun with no TRX, and no test fixture was created. Specialty Infrastructure
Tests DLL diagnosis/rebuild remains paused. The earlier 05 build failure remains
its separate preserved result and is not relabeled by this successful compile.

### Consent-source pure App rule result

The focused 2026-11-08 run selected exactly the single
`AnalysisConsentSourceContractTests` class. Original handle `78714` reached
terminal/full-post `5ccd26` with tool exit 0. The TRX contains one class and
eight methods representing eight cases, with eight unique definitions, results
and test entries. All eight passed; failed, not-executed/skipped and additional
cases are all zero.

This result validates only the eight pure Application contract/rule cases and
their original three-project compile graph. It does not run Infrastructure,
SQL, EF, real grant persistence, a Host, product data or UI, and it supplies no
actual consent or authority. The separate Infra build's test-assembly cause
remains Unknown and its three owned Gate Facts remain NotRun with no TRX.

### Consent-source persistence production compile

The later 02 production build compiled the current consent rows,
configuration, coordinator, `MediaDesktopDbContext` mappings, migration source
and model snapshot. Original handle `61169` reached terminal/full-post `527c0f`
with SDK/tool exit 0 and 0 warnings/0 errors. The tested final
`EfAnalysisConsentSourceCoordinator` is `43422B` with SHA-256 `168DF256`; the
actual Infrastructure DLL is `3921408` bytes with SHA-256
`951F6C0C5FA3DFF27FEEE65D73EA6A03B7AF380637E9020BEC9CF213096CAFC4`.
Passive PE inspection confirmed all seven expected consent persistence types.

This is a production compile and passive metadata result only. Persistence
remains NotRun/NotWired: no EF model instantiation, SQL, migration application,
DI/Host/UI wiring, real consent, grant issuance or product behavior was
exercised. The original three Infrastructure Gate Facts remain NotRun with no
TRX. This current README status is a later documentation update and does not
alter the fixed input snapshot used by the earlier eight-case App run.

### Grant-consumer production compile

The current Grant-consumer four-source revision was production-compiled under
original handle `4855`, reaching terminal/full-post `258643` with SDK/tool exit
0 and 0 warnings/0 errors. RESULT `93413AF0` is `20682` bytes with SHA-256
`93413AF09DC05BCED6B94CDBFB4C1AECC5EC84805AD9BDF9FCFDDA79E9C62A7B`;
the actual Infrastructure DLL is `3930624` bytes with SHA-256
`5E2050DFA01924289A83F62311AA97D3B0712D640B755C94D69E1DB1C08EC38C`.
Passive PE inspection confirmed six expected types and ten expected methods.

Persistence remains NotRun/NotWired: no real user authorization, DI wiring, SQL
or EF execution, migration application, live consent/grant interaction or
product behavior was exercised, and the three Infrastructure Gate Facts remain
NotRun. The earlier seven additional synthetic test definitions outside this
production graph passed source review only and remain NotCompiled/NotRun; they
are not claimed as passed tests. Five newer definitions are also source-reviewed
and NotCompiled/NotRun, bringing the reviewed external set to 12. This update
does not alter the original run files, binding document or fixed App-eight input
snapshot.

### Grant replay result

The focused run on 2026-11-08 selected exactly
[AnalysisGrantReplayRulesTests.cs](../../../tests/TraceFold.Media.Application.Tests/Analysis/AnalysisGrantReplayRulesTests.cs).
It reported 10 of 10 declared cases passing across seven methods and one
Theory. All four Theory parameter cases matched, with zero skipped or failed
cases. Original handle `72412` reached terminal receipt `2039ff` with tool
result 0. The RESULT file is `12006` bytes with SHA-256
`02722FF4304A40D94D7F200189D81D134BD2696AF2B9C5716F4FEF0E2F618906`;
the TRX is `17811` bytes with SHA-256
`3C5A010AECE83B0DCB2D0DE42DE4C0B9EAE62271E4A5B41F749E38E0C92F864D`.
These are optional local verification artifacts, not tracked files or public
navigation.

This result validates the pure historical replay decisions only. It does not
grant present authority or establish a new grant write transaction, SQL CAS,
production DI behavior or a durable replay race.

### Prior persistence-seam result

The separate focused run on 2026-11-01 selected exactly
[AnalysisFoundationContractTests.cs](../../../tests/TraceFold.Media.Application.Tests/Analysis/AnalysisFoundationContractTests.cs)
and
[AnalysisPersistenceContractTests.cs](../../../tests/TraceFold.Media.Application.Tests/Analysis/AnalysisPersistenceContractTests.cs).
It reported 104 of 104 cases passing across 96 declared methods: 104 result
rows, 104 unique definitions and 104 unique results, with zero failed or
skipped cases. Foundation contributed 61 cases and 57 methods; Persistence
contributed 43 cases and 39 methods.

The prior run's locally generated optional verification evidence,
`artifacts/reports/plan-foundation-20261025/i0-analysis-persistence-seam-app-runtime-20261101-02/i0-analysis-persistence-seam-app-runtime-20261101-02.trx`,
is `168275` bytes with SHA-256
`A1D3133E131630712B7391DDB3556A4143169321F6CCC4E63EA9C65A2252E5CB`.
The TRX is not tracked and is not included in a fresh clone; it is not public
navigation.
The original handle `92399` reached true terminal/full-post with zero owned
runs. SDK started at `2026-11-01T03:46:19.5060023Z`, ended at
`2026-11-01T03:47:33.9954145Z`, and exited 0. SDK, outer, controller,
most-outer and tool layers all exited 0. All 6,560 bound input rows had zero
post-change; User and Machine PATH values/types, the parent environment and
the observed CPU settings were restored unchanged.

Run effects are layered. Normal SDK/build/discovery/testhost/log/TRX I/O and
BCL internal native behavior are host effects distinct from the selected test
bodies. Existing global discovery providers include the Startup
`GetTempPath` read-only OS/environment query, `Path.Combine`, `Guid` and a
bodyless record, plus Ingest enum/Boolean theory data. The selected bodies
cover only the memory contracts and `publicType.GetMethod` metadata reflection.
The App3 graph excludes the seven Infrastructure auxiliary files, so this
104-case run does not validate those codec sources compile or round-trip.

Actual CPU readback was limited to SDK process `39388`: one active processor
group, affinity mask `1` and `Idle` priority. Descendant-process settings are
inheritance inference only and were not individually read back.

The tested source point for that earlier 104-case run is identified by the 16
production-file pins
and two test-file pins in `SourcePoint.current-01.json` (`9771B` /
`16AA2B15173DF0B7616C48B771F67F15099445C73A17861551C3CF5E5AC4EEF0`).
Representative pins are Identity `10113B` /
`ADDB3D2F61BEE1FA3C492BBFFBE03969B2882BACCC65B39588C719756BE46030`,
metadata processor `16493B` /
`3B4CF95AD6AF9AC05F93C050362D07C4789A293144AE0A2282D9CC40C8A7AC08`,
persistence contracts `50967B` /
`1DF5111C5C89A573B24370B6A97A1B53F5854421482FC186D65CA1DE0B987A43`,
Foundation tests `89433B` /
`2B4DBF56891B551ECD98B156E59624F0DBAA5728F4BD1F67A7A8208577B226AC`,
and Persistence tests `98477B` /
`4779B8227043B460A2588B89230086F5B2F547A7AB5A3DAA758BA45D8A815DD2`.
The bounded graph and invocation are recorded in `AppScope.current-01.json`
(`12929B` / `CFD542F27E016807D89C91285D40319FDA103E49916B2547DFC0E21C0434998C`)
and Main scope `11434B` /
`57C1E1CD3294A24FEB39959E74DDC183912CAF2576637D6EF14647132687E729`.
The graph is exactly Application.Tests -> Application -> Domain.
`SourcePoint.current-01.json`, `AppScope.current-01.json` and the Main scope
are locally generated optional verification metadata and are not provided with
a fresh clone.

The earlier 61-case / 57-method Foundation result is a separate historical
checkpoint. Its acceptance and evidence validate only that earlier point; they
do not authorize or prove this expanded persistence seam.

This README status update was made after those 15-case and 104-case runs and is
not part of either original tested input. The earlier 104-case tested README
remains `17754B` /
`869EE6B4FE35EE17FF2E74060FAB762751BC1FC0C929E0EDC7334F76FB247D74`
in immutable evidence.

The passing results validate only their respective in-memory contracts,
deterministic metadata rules and public metadata behavior. They do not validate
a real persistent implementation or product integration described below.

## Identity and invalidation

`AnalysisTargetIdentity` keeps these current asset facts separate:

- `SpaceId` and `AssetId`
- `SourceSha256`, an observed content hash rather than a path or read capability
- `MetadataVersion`
- `PageOrderVersion` (nullable when page order is not observed/applicable)
- `LifecycleVersion`

`AnalysisProcessorIdentity.InputDependencies` declares which dimensions affect
one processor's result. `AnalysisIntentIdentity` snapshots only those declared
versions. Metadata-rule candidates therefore depend on content SHA and metadata
version. A per-page OCR processor can depend on content SHA plus its stable page
ID/region, while a processor whose output depends on logical reading order
declares `PageOrderVersion` itself. Capability names do not imply a blanket
version dependency. A processor that declares the page-order dependency cannot
create an intent when its target has no observed value. Lifecycle version is an
authorization/ABA gate, not an unconditional artifact cache key.

Parameter fingerprints are uppercase SHA-256 over the UTF-8 version prefix
`tracefold.analysis.parameters.v1` followed by canonical JSON. Object keys are
ordinal-sorted; arrays preserve order; only null, Boolean, 64-bit integer,
string, array and object values are accepted. Paths, grants and capabilities
are not processor parameters. The metadata-rule parameter object also contains
a locator schema version and the typed locator's stable IDs/geometry/range;
this snapshot is data only and grants no file or content access.

`ParameterFingerprint` is still only the processor-parameter component, not a
complete artifact-cache or job idempotency key. Reuse/lookup must use the full
`AnalysisIntentIdentity`: space/asset, declared version dimensions, processor
and model identity, typed locator, and parameter fingerprint. A store must not
look up or reuse work from the parameter hash alone even when the current
metadata-rule implementation also includes its locator in that hash.

## Locators

- Whole asset
- Page region: stable page ID, top-left-origin pixel rectangle, half-open edges
- Audio range: stable track ID, half-open millisecond offsets
- Face region: stable page ID, zero-based face ordinal and pixel rectangle

A current display/page/track ordinal is not used as stable identity. A face
ordinal is a location component within a stable page, never a person identity.

## Grant and execution gates

`AnalysisGrant` binds a grant ID, explicit target snapshot, locator, sorted
capability set, source ID/revision, authorization revision, issue/expiry times
and revocation generation. Possessing the record is not authority.

`IAnalysisGrantValidator.ValidateAsync` must read current source revision and
revocation generation. `AnalysisGrantValidationRules.Evaluate` is the pure
snapshot evaluator and records the evaluation time. `Covers` verifies that a
validated grant still covers an intent's capability, locator and declared
dependency versions, and rejects use after the grant expiry. Every claim/start,
processor call and artifact publication must obtain a fresh validator snapshot;
reusing a cached result cannot detect later source revision or revocation
changes. Historical jobs or artifacts cannot restore an expired, revoked or
changed grant.

The current `EfAnalysisGrantValidator` source obtains one exact retained space
use and provider-owned context from the managed-space gate. Its
validation
read uses a deferred `IsolationLevel.Serializable` SQLite transaction enlisted
on that context, so grant, source-generation and target reads share one
connection and read snapshot. The connection lease closes only a connection
that this validation layer opened. An injected UTC clock supplies the initial
evaluation time; after resource release the validator repeats cancellation,
trusted-clock non-regression and expiry checks before returning `Valid`.
The current source delegates preflight, caller-transaction reads and post-time
checks to `AnalysisGrantTransactionValidator`; that helper borrows the enlisted
context transaction and never acquires, commits or disposes the caller-owned
space/context/connection/transaction resources.

Within that snapshot the validator checks the complete source, restore and
revocation generations and durable revocation markers. A candidate target must
still be an `Active` media asset with the exact content SHA, metadata version
and lifecycle version. For a page-order Comic target, it must also have the
current active volume/source version, the matching source length/SHA and order
version, and a current non-superseded order snapshot. `Valid` is only a
historical authorization result from the completed read; it is not a live
capability over files, content or mutation, and later job/artifact writes must
repeat their scope and current-state checks in the write transaction.

No authorization producer is defined at this source point. In particular,
ordinary metadata edits do not automatically advance `SourceRevision`; the
real source/restore/revocation event producer remains to be defined.

### Consent-source contract

`AnalysisConsentSourceKey` identifies a source by `SpaceId`, source kind and
stable source ID, so multiple sources can coexist in one space. One
`AnalysisConsentConfirmationRequest` can cover a group of explicit scope
entries, each binding an asset and typed locator, plus a capability set and an
explicit UTC approval window. `ExpectedMetadataVersion` is only a
confirmation-time staleness guard: it participates in the full confirmation
effect, but is deliberately absent from the durable group scope so later
ordinary metadata edits do not mutate approval history or force individual
reconfirmation.

For a new confirmation, `AnalysisConsentSourceRules.Confirm` first replays a
matching immutable operation receipt by full effect. Otherwise it requires a
known current generation matching the request's complete source/restore/
revocation tuple, the expected source authorization revision, an active time
policy and current selection targets matching their confirmation-time metadata
versions. An `Apply` decision only proposes the next source head and immutable
receipt; it does not write or grant live authority. Current support is
deliberately limited to `MetadataRuleCandidates` with whole-asset locators.

The durable group scope remains long-lived while every grant binds its own
current target. `AnalysisConsentSourceRules.BindGrant` requires the active
current source head, its matching immutable confirmation receipt, the same
current full generation, an in-window time policy, the requested
asset/locator/capability in that group scope, and the caller's current target.
The returned binding carries the current target snapshot (including current
metadata/content/lifecycle/page-order versions), not the older
confirmation-time metadata observation. A restored or changed target
generation therefore fails closed without rewriting the approved group.

`AnalysisConsentSourceRules.Withdraw` is source-local: a CAS on that source's
authorization revision changes only its head to `Revoked`; it does not advance
the whole-space grant `RevocationGeneration` or another source head. A matching
withdrawal receipt replays before current-head interpretation and remains
historical evidence only. The existing whole-space grant revoke remains a
separate operation.

`AnalysisConsentRevisionLimits` reserves `long.MaxValue - 1` as the highest
`Active` source revision and `long.MaxValue` as the terminal `Revoked` value
reachable only by withdrawal. Confirmation never proposes `long.MaxValue`; a
source withdrawal may advance an `Active` `long.MaxValue - 1` head only to
terminal `Revoked` `long.MaxValue`. A terminal revoked head cannot be confirmed
again or otherwise re-enabled; matching historical receipts still replay only
as history.

The Application files provide contracts and pure decisions; the Infrastructure
source adds isolated head/receipt persistence without executing it. No
production write gate, DI registration, current-source lookup consumer or
confirmation UI is wired. In particular, library selection `Capture()` is not
user approval: the real UI must submit one explicit group confirmation and must
not require per-asset clicks merely because grant persistence is target-scoped.
The eight pure App rule cases pass, but no actual approval or authorization is
proved.

### Consent-source persistence source interface

`AnalysisConsentSourceHeadPersistenceRow` is the current mutable source head,
keyed by `(SpaceId, SourceKind, SourceId)`. Its full prior row forms the CAS
guard when a confirmation or source withdrawal advances
`AuthorizationRevision`. `AnalysisConsentSourceOperationPersistenceRow` is a
separate operation receipt keyed by `OperationId`, with canonical equality,
group fingerprint, generation tuple and full scope/time data; it is history
once written. The coordinator reads the operation first: a same-full-effect
historical confirmation or withdrawal returns its exact stored receipt as
historical replay only. It neither treats that old scope as a current head nor
creates live authorization.

The head and confirmation receipt retain the complete ordered `ScopeEntries`
list as LF-delimited rows of canonical asset ID, locator kind and standard
Base64-encoded UTF-8 locator data; this is not a JSON encoding. Each item
contains its asset ID and typed locator, together with exact capabilities and
UTC time policy. The row codec decodes every entry and requires canonical
round-trip equality; it does not replace the selected items with one space-wide
scope or otherwise enlarge the approved business scope. Current
confirmation and withdrawal support is the pilot
`ExplicitAssetSelection` with exactly `MetadataRuleCandidates` and only
`AnalysisWholeAssetLocator` entries, so the user confirms one explicit group
without per-file clicks.

During confirmation target reads, every selected asset must be Active. A Comic
also requires its current active volume/source version, non-retired source,
current non-superseded order snapshot and matching source length/SHA; missing or
changed page-order chain data fails the confirmation target check.

`EfAnalysisConsentSourceCoordinator` acquires the real
`IAnalysisGrantPersistenceSpaceGate`, retains its
`IAnalysisGrantPersistenceSpaceUse` and provider-owned
`IAnalysisGrantPersistenceContextUse`, and performs head/receipt work in one
transaction. A new head is inserted, or the mutable head is updated only when
the complete prior row still matches; the immutable operation receipt is added
in that same save/commit. Confirmation commits only the source head and
operation receipt: it does not create or sign an `AnalysisGrant`. The
configuration, `MediaDesktopDbContext` mappings,
`20261108150000_I0AnalysisConsentSource` migration source and model snapshot
declare this schema only. No migration has been applied, no SQL has executed,
and no real stored consent, grant authorization or product path exists.

### Grant creation and validation over approved source

The current Grant consumer revision is production-compiled/NotRun/NotWired;
see [Grant-consumer production compile](#grant-consumer-production-compile).
Create retains the real space gate/context in one transaction, resolves an existing
Grant ID by full-effect replay first, and for a new effect rechecks the complete
global source generation. It then reads the exact source head and that head's
original immutable confirmation receipt, plus the current target through the
shared `AnalysisGrantCurrentTargetReader`. The reader requires an Active asset;
for Comic targets it validates the current active volume/source version,
non-retired source, current non-superseded order snapshot and matching source
length/SHA.

Before returning the whole stored Grant, every capability in that stored Grant
must pass `AnalysisConsentSourceRules.BindGrant` and match the exact grant
source, authorization revision, current target, locator and current revocation
generation; the returned validation remains for the caller's original requested
capability and does not add a capability to the request. Both time windows must
hold: the approval receipt and source scope start no later than grant issue;
the validation time is before grant expiry; and grant expiry cannot exceed the
approved source-scope expiry. Create inserts the Grant only after the same
bindings and windows pass. Confirmation itself still creates no Grant.

The validator performs the same consent-head, original-receipt and shared
current-target checks inside its deferred Serializable read snapshot, alongside
the global source/restore/revocation checks. After resources are released it
rechecks cancellation, trusted-clock non-regression and both grant/scope expiry.
Grant and consent operation historical replays return their original records
before current authority interpretation; they do not become live authority.
Source withdrawal is keyed by its exact source, so revoking source A changes only
A's head and leaves source B's head and its existing Grants independently
validatable.

These four sources remain source-only: no real user confirmation, DI wiring,
SQL execution, persisted consent/grant interaction or product authorization was
exercised, and the three Infrastructure Gate Facts remain NotRun.

### Trusted consent request production compile

Original runtime handle `29156` reached terminal/full-post with SDK/tool exit 0
and 0 warnings/0 errors. `RESULT-01.json` is `32093` bytes with SHA-256
`17A6298C611AD2A632B462B3B34DDFD01D1DF04EF8CF5346444EAAD1852E2C15`;
`PASSIVE-PE-RESULT-01.json` is `12586` bytes with SHA-256
`4CA42846A1D0952F96491AEB73738EF564F95E43348DF2AAB5E5E2962765A5F9`.
Passive PE confirmed 10 expected types, 30 methods, 2 enums and 8 constants.
Both files are local verification artifacts under
`artifacts/reports/plan-foundation-20261025/i0-trusted-consent-request-production-runtime-20261108-01/`;
they are not public navigation. This is production compilation and metadata
evidence only. The source remains NotWired and its real confirmation, dialog,
one-shot commit, persistence-transaction and test behavior are NotRun.

### Trusted consent command request

`IAnalysisConsentCommandService` exposes only
`RequestConfirmationAsync(IReadOnlyList<LibrarySelectionEntry>,
AnalysisConsentTimePolicy, CancellationToken)`. It accepts no source ID,
operation ID, confirmation flag, permit or completion callback. The service
defensively copies and validates the selection and derives a stable group source
ID from the scope schema version, Space ID, sorted whole-asset locators and the
fixed `MetadataRuleCandidates` capability. Time policy, metadata expectations
and operation identity are excluded from that source identity.

The resulting `AnalysisConsentReview` is immutable and lists each active target
with its actual display text, filename, content hash, metadata/lifecycle
versions, page-order value and whole-asset locator. It also carries the complete
source generation, current head revision/state, operation ID, fixed capability
and exact UTC policy. `IAnalysisConsentReviewDialog` is a trusted port fixed when
the internal service is constructed; it is not a request argument.

The production Infrastructure graph compiled this source successfully, but it
has no dialog implementation, production DI or user-confirmed caller source.
Runtime behavior remains NotRun/NotWired, and programmatic invocation does not
itself represent human approval. Only an explicit dialog `Accept` allows the
internal one-time commit path; default/unknown decisions, decline, stale review
or cancellation do not write. Confirmation still creates only the source head
and operation receipt, never an `AnalysisGrant`.

`AnalysisConsentReviewDecision` keeps `Unknown`/`default` distinct from an
explicit `Decline`; both are non-affirmative, but an unknown value maps to the
safe `ReviewInvalid` result rather than being reported as user decline.
`AnalysisConsentCommandStatus.HistoricalReplay` is distinct from `Committed`.
It carries the original operation ID and receipt as historical replay evidence,
is not a new commit, and grants no current authority. The public result keeps
only these safe status/association fields and a safe reason code; internal
failure causes and cleanup details are delivered separately to a trusted
internal receiver that is fixed when the implementation is constructed.

### MetadataRule run admission

`AnalysisMetadataRuleRunAdmission` is an internal Infrastructure-only admission
source for one `MetadataRuleCandidates` run request. Its request contains only
an existing consent source key and asset ID; it does not accept caller-supplied
Grant IDs, target facts, receipts or Verified state. The admission derives one
target-scoped `WholeAsset` Grant from the current persisted consent/head receipt
and current generation, caps expiry at the earlier of durable scope expiry and
five minutes, and performs the existing current Grant validation before
returning `Ready`.

The source uses a private create-only write gate bound to the exact derived
request, fixed SpaceId, first retained data-root and database identities, and a
one-time `Interlocked` consume. Historical Grant ACKs remain `Historical` and
never become `Ready`; a known creation followed by failed current validation is
`CreatedButUnavailable`, while uncertain outcomes default to `Unknown`.
Repeated calls through the same internal request instance retain the first
derived request/time/target/receipt/physical binding and reconcile by the
original Grant ID instead of issuing again. Derivation, Find, Create and
Validate preserve their primary failures before ordered close failures.

The `I0-CONSENT-INFRA15` 02 execution compiled the preceding admission source
with SDK exit 0 and zero warnings/errors, but the required original test
assembly was absent, so all 15 tests remained NotRun. Its `RESULT-01.json` under
`artifacts/evidence/i0-consent-infra15-execution-20261108-02/` is `21701` bytes
with SHA-256
`39F1F7DDC71056513CCCBD2516CD5E643BE064D7171B84581ED31FCECD78D870`.
The current admission and diagnostic revisions are production-compiled in the
later Job02/Manual graph at admission pin `57260B` / `6798B173…`. Their
behavior remains NotRun/NotWired; no processor, job, artifact, SQL, DI, Host,
UI or product behavior was executed.

The persistence interfaces below own request admission, queued reads,
expected-revision CAS transitions, current authorization checks and atomic
artifact-plus-job publication.

## Generation control

`AnalysisGenerationControlKind`, `AnalysisGenerationDimension`,
`AnalysisGenerationEventKind` and `AnalysisGenerationEventBinding` form the
source model for source-revision, restore-generation and revocation-generation
changes. An event binding is durable data supplied by an active-space or
restore-boundary verifier. Its constructor and
`AnalysisGenerationEventKind` are shape checks, not live authority or proof
that the event occurred.

`AnalysisGenerationInitializeRequest` creates a generation tuple only when the
space is known absent. `AnalysisGenerationAdvanceRequest` requires the exact
expected tuple and changes exactly one dimension by one. Negative external
generations, rollback, no-op writes, skipped steps and 64-bit overflow fail
closed during request construction. The request observation time is excluded
from `EffectFingerprint`; operation ID, space, dimension, expected/next
generation and full event binding are included.

`AnalysisGenerationControlRules` accepts separate typed
`AnalysisGenerationOperationLookupResult` and
`AnalysisGenerationCurrentReadResult` values. Both distinguish `Found`,
`KnownAbsent` and `Unknown`. An unknown operation lookup or current-generation
read returns a fail-closed `Unknown` decision; neither is converted to null,
`NotInitialized` or an apply decision. A found operation with the same full
effect replays the original record before current-state interpretation, while a
different effect is a typed conflict. The pure rule's `Apply` decision means
only that the observations passed the pre-transaction checks. It does not mean
that a write succeeded or that live content authority exists.

`AnalysisGenerationControlStatus.Initialized` can only acknowledge an
Initialize record, and `Advanced` can only acknowledge an Advance record;
contradictory record/status pairs are rejected. `Replayed` preserves the
original record kind.

`IAnalysisGenerationBoundaryVerifier` is the mandatory pre-write trust seam for
a new operation. It must verify the complete request effect fingerprint against
a live active-space or restore-boundary event. A missing verifier, a non-Verified
result or an effect-fingerprint mismatch returns `Unknown` and causes no insert
or advance. SQL expected-generation CAS is insufficient without this check.
An already stored operation with the same full effect replays its original
acknowledgement before live verification and is not treated as a new write.
The public event binding, durable record and public verifier result are data,
not authority; no `IsTrusted` flag or constructor creates live authority.

`IAnalysisGenerationControlStore` is the narrow persistence seam:
`FindOperationAsync`, `ReadCurrentAsync`, `InitializeIfAbsentAsync` and
`AdvanceAsync`. A real implementation must resolve the operation first, obtain
the required boundary verification, obtain a current generation with an
explicit Unknown state, and perform insertion or expected-generation CAS with
the operation record in one protected transaction. Grant creation must read an
existing valid generation and must never seed, initialize or advance it
implicitly.

The current production-compiled EF implementation is bound to one assigned
space and requires the internal managed-space gate before it opens a context. It
retains
one provider-owned space/context use through preflight, boundary verification,
the protected transaction and cleanup. Initialize re-reads both the operation
and current generation inside that transaction and writes the generation and
immutable ACK together. Advance only replays an existing same-space ACK; a new
advance returns Unknown because no real source/restore/revocation producer is
connected. `CurrentSpaceAnalysisGenerationBoundaryVerifier` consumes only
existing first-activation evidence from the exact retained managed lease. It
does not Ensure, append, mint provenance or write the activation ledger, and it
returns the request effect fingerprint only after the operation, event, space,
descriptor, sequence, UTC instant and producer initial tuple agree. A trusted
clock must also be no earlier than the recorded activation event. A matching
historical ACK replay returns before a new-write verifier is required. This
source path is compiled but not run, registered in production DI or backed by
live database authority.

## Job transitions

`AnalysisJobStateMachine.Apply` requires the exact current revision and, for
claimed work, the exact owner ID, ownership token and unexpired claim. Queued
and claimed cancellation are distinct from running cancellation, which requires
request then confirmation. An interrupted job has its own explicit cancellation
transition.

Reboot/restart reconciliation can move claimed, running or cancelling work only
to `Interrupted`. A later explicit `Resume` creates a new attempt in `Queued`.
Nothing automatically replays on startup. Terminal jobs cannot transition.

## Persistence seam

`AnalysisJobRequest` separates request, job and transition IDs. Its full
canonical intent fingerprint covers the asset, declared dependency versions,
processor/model identity, typed locator and parameter fingerprint. The request
payload fingerprint adds coalescing mode and optional `RetryOfJobId`; arrival
time and grant adjudication are not part of semantic work identity.

For one request ID, the same full payload returns the original acknowledgement
and a different payload is a conflict. A different request may coalesce only
with an active job whose authorized-effect binding is identical and still
passes a current authorization check. Terminal `Cancelled`,
`Failed` or `Stale` work requires a new request and therefore a new job with an
explicit retry reference. `Interrupted` work resumes the same job through its
explicit resume operation. Intent is not globally unique for the job lifetime.
An idempotent acknowledgement does not authorize later execution.

`AnalysisJobRequest.PayloadFingerprint` is intrinsic machine-work identity.
`AnalysisAuthorizedJobRequest.EffectFingerprint` separately binds grant ID,
the full target versions (including lifecycle), locator, capability and the
expected source/restore/revocation generation. The reconstructed job snapshot
also retains the target binding and recomputes this effect fingerprint from
request plus binding. Re-observing the same binding at a different validation
time is idempotent; changing the binding is a typed conflict. It never silently
rebinds a job or restores execution.

`AnalysisJob.Restore` reconstructs a persisted job only after validating state,
revision, attempt, claim, artifact and reason shape. A readback never restores
execution authority. Expired historical claims may be inspected but cannot be
renewed or used to resume execution.

`AnalysisJobTransitionFingerprint` is only the intrinsic transition payload.
Each Start, Resume, Claim, Renew, Control and publication request exposes a
separate operation payload fingerprint that includes its transition plus the
relevant grant/generation, stop authority, publication tuple and manual snapshot
as applicable. A store must first resolve the transition ID, compare that
operation fingerprint, and only then CAS or replay the original result. A
duplicate ID with different content is a conflict.
Fresh evaluation time is excluded from those operation fingerprints. Re-reading
the same grant/generation later may therefore reproduce the original
acknowledgement with the same operation ID and payload; current-time admission
is required only when the operation ID has not already been recorded.

`IAnalysisProcessor` now receives the verified job snapshot, current grant
validation and current source/restore generation. The metadata processor checks
that the grant ID and the source/revocation fields agree with the persisted job
binding before producing candidates.

`EfAnalysisJobStore` now supplies source implementations for all nine methods
declared by `IAnalysisJobStore`. The three reads are `FindAsync`,
`FindQueuedAsync` and `ReadInterruptedAsync`; they are historical evidence and
do not restore execution authority. `ReadInterruptedAsync` probes for 513 rows
and returns the whole result as Unknown when the 512-row bound is exceeded.
The six writes are `AcceptRequestAsync`, `ClaimNextAsync`, `RenewClaimAsync`,
`StartAsync`, `ResumeInterruptedAsync` and `ApplyControlTransitionAsync`. The
request/claim/renew/start/resume paths use the caller's protected transaction
for replay lookup, current authorization, CAS and acknowledgement mutation.
Control transitions require a separate scoped control authority; no producer
is registered in the current source, so the default path fails closed as
Unknown without a write.

This nine-method surface is production-compiled/NotRun/NotWired and the job
migration is not applied. It does not include artifact selection,
artifact-plus-`Complete` publication, cache reads, a scheduler, worker loop,
retry/backoff runtime or product composition. Those remain separate interfaces
and unimplemented paths. The current source pins are `EfAnalysisJobStore.cs`
(`29592B` / `33BEE0FD…`), `EfAnalysisJobStore.Writes.cs` (`76253B` /
`D9B82429…`) and `AnalysisJobControlAuthorityGate.cs` (`3076B` /
`1E6A9F46…`).

Bounded active-job selection uses parameterized `FromSqlInterpolated` SQL with
the active predicate before the limit and orders full-precision UTC TEXT
timestamps followed by `job_id`. A failure acknowledgement may omit a snapshot:
an exact retry can replay the stored failure, and a changed same-ID payload is
detected as a conflict, but the missing snapshot prevents distinguishing that
conflict as a specific binding conflict. SQL translation, UTC round-tripping
and ordering remain NotRun.

An earlier actual production compile attempt reached full post with zero owned
processes, but the SDK exited 1 with 0 warnings and 4 errors and produced no
successful new DLL. The preserved failure had one Job Writes `CS0136` local `snapshot`
collision and Grant Writes `CS0246` twice plus `CS1503` from the missing EF
Storage import. The fixed source pins are Job Writes `76253B` / `D9B82429…`
and Grant Writes `45574B` / `1D5BA08B…`; the first renames the local to
`candidateSnapshot`, and the second adds only
`Microsoft.EntityFrameworkCore.Storage`. The same-scope production regression
then passed compilation with original handle `23776` / full post, zero owned
processes, SDK `73468` exit 0, 0 warnings and 0 errors. The new Infrastructure
DLL is `4242944` bytes with SHA-256
`125953FA3DC6EF410B4D0881135D8E4C18CB9AD604B1CF410B8192BBCA0DB5D4`;
`artifacts/reports/plan-foundation-20261025/i0-job-persistence-production-runtime-20261109-02/RESULT-01.json`
is `19528` bytes with SHA-256
`7197BEC79A6456518D139A7089396ADAD98D3F7FE7C2A864219DEB5E23068AC8`.
This is compilation only, not runtime acceptance. Independent review passed for
that compile scope. The build bound the earlier README snapshots `76768BCD…`
(Application) and `C0530A89…` (Infrastructure), not these current physical
bytes; this paragraph was synchronized after the full post.
SQLite/EF/model execution, migration application, real-space
authority/behavior, production DI, Host and product remain NotRun or NotWired,
and the 12 job-store test definitions remain NotCompiled/NotRun with no TRX.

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

The separate Manual mapping/reader/Store/Writes/gate source is dormant and
production-compiled/NotRun/NotRegistered/NotWired. No migration, DI
registration or production append authority is connected. Successful write, head CAS,
revision+head atomicity, database constraints, granted authority and
unknown-commit retry are DeferredUntilMappingRegistered. The final test
definition pin is `39391B` /
`1EEEC22085AC6E1FB0A6A5E9A17FDBBE901D1757852EFDC1B50A5FB7A8722ACB`,
with 11 Facts. It is NotCompiled/NotRun with no TRX. Primary limited static
review PASS covers that exact definition only and does not claim behavior; no
test is claimed passed.

Claim selection and lease renewal require current grant, source revision,
restore generation and target lifecycle checks inside the protected store
boundary. Renewal preserves the original claim acquisition time and principal,
rejects expired or mismatched claims, and must extend rather than shorten the
lease. `Start` and `Resume` have separate current-authorization requests.

Cancel, interrupt, failure, restart reconciliation and stale marking use a
separate scoped `AnalysisJobControlAuthority`, not a content grant or a
permanently valid flag. Those safe stop paths remain available after content
authorization loss while still requiring the appropriate expected revision and
owned claim.

`IAnalysisGrantPersistenceStore` declares grant create/read/revoke and current
source-generation reads. The generation includes source revision, active
restore generation and revocation generation. A persisted grant is evidence
only; every content-bearing operation must re-read the current records.

Grant and revocation identities are scoped to one `SpaceId` in this
source-stage contract: `GrantId` is unique only within its space, and
`RevocationId` is scoped the same way. The current model configuration defines
`analysis_grants` with composite key `(SpaceId, GrantId)` and unique
`(SpaceId, RevocationId)`, and `analysis_grant_revoke_acks` with composite key
`(SpaceId, RevocationId)`. Any future grant-operation acknowledgement must keep
its `(SpaceId, Kind, OperationId)` boundary. This does not change the existing
generation-control operation identity semantics, whose operation ACK is global
by `OperationId` while its payload is explicitly space-bound.

User-data backup and restore preserve a whole SQLite database while the restore
new-space flow requires a new target `SpaceId`. Rows copied under the historical
source `SpaceId`, including grant, revocation and operation identifiers, remain
history only and cannot authorize the current space. A future runtime must bind
lookups and writes to the exact live managed-space lease and current database
identity; an internal non-empty space/partition argument alone is not a
credential. Same-`SpaceId` in-place restore is not supported. If it is added
later, a durable trusted restore-completion epoch is required before any copied
generation or grant row may be treated as current.

`AnalysisGrantReplayRules` is a pure replay layer over a caller-verified
historical record. Create replay compares the active space, `GrantId` and the
complete canonical grant, including target versions, locator, source identity,
authorization revision, issue/expiry instants, sorted capability values and
revocation generation. It does not use the retry's creation time or expected
restore generation as creation identity, and it returns the original grant,
creation-era generation, original UTC `CreatedAtUtc` and null revocation marker
without filling them from current state. If the verified historical row has
already been revoked, that input remains revoked unchanged; a new unmarked
create-ACK projection is built from its original grant, generation tuple and UTC
creation time. A half-present or malformed revocation marker is Unknown. A
different grant with the same ID is a typed conflict; malformed, unknown or
cross-space evidence fails closed without echoing a record.

Revoke replay consumes the verified persisted `AnalysisGrantRevokeRequest`
directly and compares its six request fields with the retry, including
UTC-equivalent revocation time. The historical grant's revocation generation is
its original issuance tuple, not the acknowledgement's next generation; the
transactional expected/next generations remain independent persisted ACK/state
fields. Only a complete request match may return the original historical
already-revoked record. A same-`RevocationId` effect change is a typed revision
conflict with a fixed reason; unknown or malformed historical association never
returns a record or restores authority. Revoking through the shared space epoch
invalidates every older analysis grant in that space, so future UI text must
describe the operation as affecting the whole space rather than only one asset.

`AnalysisArtifactPublicationKey` is the complete machine-publication tuple:
intent fingerprint, schema key/version, artifact kind, canonical payload hash,
sorted parent set and supersedes ID. Fresh artifacts are read by job and kind
without imposing whole-intent uniqueness that would erase distinct lineage
branches. Current cache-hit reads require current authorization, source/restore
generation and the current manual-head fingerprint. Raw by-ID and by-job reads
are history only and do not authorize reuse.
The cache caller must perform a new current authorization check; it cannot reuse
the producer job's old grant or lifecycle observation.

`AnalysisArtifactPublicationRecord` stores that tuple with the artifact, its
manual-state fingerprint, publication time and historical creator job. Cache-hit
reads compare both current manual state and the stored publication metadata.
Cross-job reuse returns the original publication record even when its creator
job differs.

### Published artifact read source seam

The current Infrastructure job-store partial defines the internal
`EfAnalysisJobStore.FindPublishedAsync(AnalysisAuthorizedArtifactLookupRequest,
CancellationToken)` source seam returning `AnalysisArtifactReadResult`. The
request binds the complete `AnalysisArtifactPublicationKey`, current
`AnalysisGrantValidationRequest`, expected source generation and expected
Manual-state fingerprint.

The read uses one retained space/context and deferred Serializable read
transaction. It validates current Grant/source/restore/revocation and complete
target facts, checks both the scalar publication tuple and key fingerprint as
one exact artifact/publication/selection relationship, and compares the
requested, stored and current Manual fingerprints. `Found` is returned only for
a Fresh artifact whose current input still matches its intent and whose current
authorization and Manual state pass. `Stale`, `Unauthorized`, `NotFound` and
`Unknown` are distinct; missing models are `Unknown`, not absence, and every
non-`Found` result carries no publication content. Validation of the creator
relationship also requires the creator job's `UpdatedAtUtc` and its sole
selection's `SelectedAtUtc` to equal the publication timestamp; after the read,
work-end and final trusted-clock checks reject invalid or expired authority.

This is a read-only source seam: it opens and owns its read transaction and
connection cleanup but performs no SaveChanges, acknowledgement, transition,
artifact-state or caller-data write. It does not implement the full
seven-method `IAnalysisArtifactStore` and is not registered in the context or
production DI.

The fixed
`EfAnalysisJobStore.PublishedArtifact.cs` input (`31149B` /
`DE99A885…`)
completed a three-library production `dotnet build` under binding
`824FED96…`.
Actual SDK PID `53524` and all six recorded process layers exited 0, with
0 warnings and 0 errors. The production input post matched all 9,384 bound
inputs with 0 changes, 0 owned runs and 0 pending writes. The emitted
Infrastructure DLL is `4386304B` /
`CD80EAF9…`. The production execution receipt is `B17469C6…`; the resource
and controller receipts are `11423C95…` and `A8B573AC…`. These runtime
receipts are local and are not included in a fresh clone; independent terminal
review is separate from this production execution receipt.

The build used this README at the execution pin `84232B` / `15BA329B…` and the
Infrastructure Analysis README at `67482B` / `46BB3654…`; these post-run
documentation edits are not part of the tested input. SQL behavior,
read snapshot/locking semantics, concurrency, cancellation, cleanup-fault
handling, EF model/schema execution, migration, DI/Host/UI and real readback
remain unverified.
`CompilerInvocationObserved` remains `Unknown` and the product assembly was not
loaded. Artifact and Manual remain unregistered and NotWired. The 44-method /
76-case Artifact publication test definition set
(`7EC2FA6D…`) remains NotCompiled/NotRun, and the original 32-case test input
remains unapproved and unchanged.

`IAnalysisArtifactStore.PublishAndCompleteAsync` is the required atomic seam for
artifact insertion or tuple idempotency plus the job `Complete` CAS. Two
independent successful writes are not an atomic publication. Publication also
requires the expected manual-head fingerprint captured with the machine result.
The candidate artifact carries its proposed new ID, but the caller's Complete
transition deliberately has no artifact ID. In one transaction the store
resolves an existing artifact ID for the same cross-job publication tuple, or
uses the candidate ID when no row exists, then writes the durable Complete
transition with that resolved ID. The job's artifact selection and `ReadByJob`
refer to the resolved row; the artifact's creator JobId remains historical and
is not part of the cross-job tuple.
The Complete transition ID is exposed as the publication request's stable
`OperationId`. Retrying that operation with the same full effect returns the
original acknowledgement without selecting or inserting another artifact.
`AnalysisArtifactPublishResult.Completed` is the value-checked success shape:
the job must be Completed with the resolved artifact ID selected, while the
job's full intent must equal the artifact's intent. The publication record's
creator job may remain a different, earlier job only when that intent matches.
For a newly published artifact, the creator job must equal the completing job;
for a reused cross-job tuple it may differ.

### Bounded artifact publication source seam

The current Infrastructure job-store partial defines the internal
`EfAnalysisJobStore.PublishAndCompleteAsync(AnalysisArtifactPublicationRequest,
CancellationToken)` source seam returning `AnalysisArtifactPublishResult`. It
does not implement the full `IAnalysisArtifactStore` and leaves
`ChangeStateAsync` out of scope. The request binds the candidate artifact and
its original Complete transition operation identity, current
`AnalysisGrantValidationRequest`, expected source generation and expected
Manual-state fingerprint.

The source is written to resolve the complete publication tuple, validate
current Grant/source/restore/revocation, claimed Running-job revision, claim,
lease, clock and Manual state, and stages artifact, publication and selection
rows with the resolved Complete transition and publication acknowledgement in
the store's existing context and single transaction. Cross-job same-tuple reuse
keeps the original artifact ID and creator job; distinct lineage branches stay
distinct. Exact operation replay returns only the original historical result.
Missing Artifact, Job, transition, acknowledgement or Manual model is a typed
unavailable/Unknown result and must not be treated as absence or success.

The dormant publication mapping enforces the complete scalar tuple
independently of its derived fingerprint. SQLite treats nullable unique columns
specially, so separate partial unique indexes cover the `NULL` and non-`NULL`
`SupersedesArtifactId` cases. Separate foreign keys prove row existence but not
that a publication's creator is the artifact's creator, or that a selection's
job/artifact/kind/intent association is the job's completed selection. The row
codec must therefore verify creator and tuple consistency, and the atomic
publication path must reject duplicate selections, resolve the exact completed
job/artifact, and return typed Unknown or Conflict rather than choosing an
ambiguous row.

The fixed source checkpoint completed a production-only compile on 2026-11-14.
Binding `AA319E64` used SDK PID `59520`; all tool, wrapper and SDK layers
exited 0, all 9,385 input files matched after the run, and the build reported 0
warnings/errors. The actual Infrastructure DLL is `4360704` bytes with SHA-256
`F85C1FEBA8680C5C1C40BBA101AAFA5A0A454F9B26D3429BBB24AB20E034F86F`.
The local resource receipt is `C101ECB7…`; the controller's terminal receipt is
`083A99F3…`. These local runtime artifacts are not included in a fresh clone;
the primary reviewer's later independent compile review is separate.
The fixed local `RESULT-01.json` summary is `FB181B80…`. The bound build used
historical documentation pins with App README `C0B7911D…` and Infrastructure
README `F135E911…`; these post-run edits are not part of that tested input.
`CompilerInvocationObserved` remains Unknown because the build may reuse
incremental outputs.

For a Publication operation, the pre-replay model-metadata guard checks the Job
ACK and Job model rows before the first historical operation query. An exact
existing ACK can therefore replay even while Artifact and Manual models remain
unregistered. A fresh publication still requires Artifact, Publication,
Selection and Manual models before current authorization, Manual, lineage and
write work. Artifact and Manual remain unregistered, with no migration/snapshot
or production DI.

This is production-compile evidence only: no real SQL provider/database,
atomicity, rollback, restart, Host or product behavior was exercised. The 36
new publication test definitions remain NotCompiled/NotRun. The new source and
this README differ from the still-unapproved original 32-case input; a later
execution must bind the then-current source, show a 0-pending quiescence
checkpoint and assess the delta rather than reuse the old caller or old hashes.

`IAnalysisManualRevisionStore.AppendIfHeadAsync` requires the exact expected
manual head. Revision and revision-ID mismatches return a typed conflict; machine
artifact invalidation remains independent and never rewrites manual history or
`MediaAssetTag`.

The Manual persistence source now has a dormant head/revision mapping and a
borrowed same-context reader, but neither is registered in the context. The
reader exposes `CheckModel`, `ReadHeadAsync`, `ReadHistoryAsync`,
`FindRevisionAsync` and `ReadStateAsync`, with typed `Found`, `KnownAbsent`,
`ModelUnavailable` and `TransactionMismatch` outcomes. It checks both Manual row
types through `context.Model.FindEntityType` before any `Set`; requires the
caller's transaction to match `context.Database.CurrentTransaction`; and owns,
opens, commits or disposes no resource. `ReadStateAsync` returns the exact head,
the complete ordered history and the canonical manual-state fingerprint.
Corruption or incomplete history fails closed rather than becoming an empty
list. An empty scope returns `KnownAbsent` from the head/history entries and a
`Found` state with null head, empty history and the canonical empty-state
fingerprint. `FindRevisionAsync` reports a missing revision ID independently;
it does not derive absence from the scope history.

The mapping declares full-scope heads, `RevisionId` primary revisions, unique
scope-plus-revision identity, the head revision concurrency boundary and
`Restrict` ownership with no cascade. It has no migration, snapshot entry, DI
registration or production append authority. The mapping/reader are
production-compiled/NotRun/NotRegistered. `EfAnalysisManualRevisionStore` and
`EfAnalysisManualRevisionStore.Writes` additionally define all three
`IAnalysisManualRevisionStore` methods: `ReadAsync`, `ReadHeadAsync` and
`AppendIfHeadAsync`. The final dormant source pins are Store `17981B` /
`5517CE102BA1BA539C2177ED65BA5475BC3AFC0AF0577EDC291BFF3596F83A40`,
Writes `23134B` /
`3C60A962C1F82F5E48762E624A54AB1CE04E08AC95350F5729D7FF38A033B62D`,
and append gate `2740B` /
`0B0C0F0C3C5290C121A4CF52B009F01B8DF944C8C4E23A491EB35E9F2B042ADA`.
Primary final source review PASS applies to those three source files only; it is
not itself a compile, test, SQL, runtime, registration or product acceptance.
The later production compile is recorded above. Scope reads only
return empty after verified absent head/history; the missing-`RevisionId`
lookup is independently KnownAbsent. Append checks exact historical replay
before the dedicated one-shot append authority, then verifies the expected head
revision/ID. When `SupersedesRevisionId` is provided, its predecessor must be in
the same scope; a null `SupersedesRevisionId` is allowed. The revision and head
are then written together. The default missing authority gate returns Unknown
without a write, and unknown commits must not be retried with a newly generated
operation identity.

The Store/Writes/gate are production-compiled/NotRun/NotRegistered/NotWired.
Their successful write, head CAS, revision+head atomicity, database constraints,
granted authority and unknown-commit retry behavior remain
**DeferredUntilMappingRegistered**.

On the first actual cleanup failure, its existing reason code can be preserved,
and a Read that has not yet entered the blocked state can carry the real
`InnerException`. A first cleanup-only failure can also use
`analysis.manual.cleanup_unknown`. The first failure and retained chain remain
internal under the same Store lock. Subsequent calls to the three blocked entry
points, `ReadAsync`, `ReadHeadAsync` and `AppendIfHeadAsync`, always return the
fixed public `analysis.manual.cleanup_unknown`; those later blocked results
expose no prior diagnostic, `InnerException` or data. The Store instance still
retains the exact unresolved resources. A future real owner must hold this same
Store instance and chain and connect an explicit disposition path before
activation. No Host or recovery path is connected, and automatic cleanup or
recovery is not promised.

The final test definition is `39391B` /
`1EEEC22085AC6E1FB0A6A5E9A17FDBBE901D1757852EFDC1B50A5FB7A8722ACB`,
with 11 Facts. It remains NotCompiled/NotRun with no TRX. Primary limited static
review PASS covers that exact definition only, no source definition is a passed
test, and no behavior is claimed. Successful granted
append, successful revision+head CAS/atomicity/database constraints and
Unknown-commit retry remain DeferredUntilMappingRegistered. Tests and Store
preserve the distinction between structural
`AnalysisPersistenceRowException` failures, codec/Domain
`AnalysisContractException` failures, and the Store's own
`AnalysisManualRevisionStoreException`. An initial actual failure can preserve
its existing reason, and an unblocked Read may carry the real `InnerException`.
A first cleanup-only failure may also use `analysis.manual.cleanup_unknown`;
later blocked calls to `ReadAsync`, `ReadHeadAsync` and `AppendIfHeadAsync`
always use that fixed code without old diagnostic, `InnerException` or data. No
Context, migration, snapshot, Grant, Job or pending Infra32 input is changed by
the dormant Manual source.

The current job mapping source declares global request-ID uniqueness, job and
transition IDs, the job revision concurrency token, the
`(JobId, AppliedRevision)` transition identity and `Restrict` historical job
relationships. That mapping, its migration/snapshot and any resulting schema are
production-compiled but NotApplied/NotRun. The dormant Manual mapping separately
declares manual head/revision identities and scope uniqueness. The dormant
Artifact mapping declares the three table identities, row revision concurrency,
full publication scalar-tuple and key-fingerprint uniqueness, and only
non-unique selection lookup indexes. It does not make the full intent unique for
a job lifetime. Request admission and active coalescing,
claim/renew/start/resume, and artifact-plus-complete each need their own
protected transaction covering the relevant current source,
restore/revocation and lifecycle reads. Any read or commit outcome that cannot
be proven known must return the typed Unknown outcome and remain unauthorized.

## Machine artifacts and manual revisions

Machine artifacts are append-only versioned records containing the job,
processor/model identity, dependency snapshot, canonical parameter fingerprint,
schema key/version, output kind, canonical payload hash, parent lineage and
supersession ID. Fresh artifacts can become `Stale` or `Invalidated`; this does
not mutate manual revisions or `MediaAssetTag`.

Artifact payloads and metadata-rule manual values must already pass
`AnalysisCanonicalJsonPolicy`: valid JSON using only null, Boolean, signed
64-bit integer, string, array and object values; duplicate keys rejected;
object keys ordinal-sorted; array order preserved; no insignificant whitespace.
Incorrectly ordered, duplicate-key, non-integer-number or non-JSON text is
rejected rather than hashed as if it were canonical.

The durable output idempotency namespace is the tuple of intent identity,
schema key/version, artifact kind, canonical payload SHA-256, sorted
parent-artifact set and supersedes ID. A random artifact ID is not the
idempotency key; duplicate tuple insertion must yield the existing artifact or
fail closed on ambiguity. A completed job separately has exactly one selected
artifact ID.

`AnalysisManualRevision` has its own persistent revision ID and monotonic
revision, target snapshot, scope, kind, canonical value hash, supersession ID
and `ExcludesMachineResult`. Manual revision and confirmation/rejection history
remain independent from machine artifacts.

## First metadata processor

`AnalysisMetadataRuleProcessor` is the real source implementation for
`MetadataTagCandidates`. Its input binds the caller-supplied target observation,
facts, allowed vocabulary and manual revisions. The processor requires that
observation to match the job intent's space, asset, content SHA and metadata
version, so another asset's facts cannot be relabeled as this job. It does not
read a path, stream or file, run a model or mutate `MediaAssetTag`.

The fixed rules can propose an extension category (`image`, `video`, `audio`,
`comic`), orientation (`square`, `landscape`, `portrait`), a fixed duration
bucket, declared source year, and explicit author/album values that are exactly
present in the allowed vocabulary. Existing tags are not re-proposed.
For each applicable tag, the highest manual revision controls. If that latest
revision excludes the machine result, the matching tag is blocked; older
revisions cannot override the newer decision.

The processor requires a running job and the exact processor identity. Its
parameter fingerprint is computed from the normalized allowed vocabulary and
applicable manual revision identities/values plus the typed locator snapshot, so
changing any of them cannot reuse an old candidate payload under the same
intent. The processor also requires a current grant that covers the same asset,
locator, capability and declared input versions.

### Metadata-rule eligibility policy

The current I1 Application source defines a deterministic, in-memory policy
over an already-published metadata-rule candidate artifact.
`AnalysisMetadataRuleEligibilityPolicy.Evaluate` accepts an
`AnalysisMetadataRuleEligibilityRequest` and returns an
`AnalysisMetadataRuleEligibilityResult`.

The request binds the existing `AnalysisArtifactPublicationRecord`, an
`AnalysisManualHeadResult`, and an immutable
`AnalysisMetadataRulePreferenceSnapshot`. The preference snapshot carries
explicitly enabled rule keys and complete caller-supplied
`AnalysisTargetIdentity` values, including lifecycle. Enabled keys are not
wildcards, and the supplied target values are not independently observed
current facts. The result exposes `Evaluated` or `Invalid` status,
`SuggestionOnly` or `AutomaticEligible` decisions, ordered rule-key and
explanation origins, the exact `MatchedTarget`, the Manual-state fingerprint,
the publication and Manual inputs, and typed reason codes. Its
`HasAutomaticEligibility` value only reflects an already-evaluated automatic
decision kind.

The policy requires candidate, processor and provenance to come from the
published artifact. It requires the existing metadata processor identity,
canonical payload and payload identity, a Manual head and fingerprint
consistent with the artifact-derived Manual scope, and an exact selected-target
match. Selected targets for other spaces or assets may coexist in the immutable
snapshot but do not participate in matching; only the artifact's exact space
and asset can supply its own full target snapshot. Any different full snapshots
under the same `(SpaceId, AssetId)` key conflict, making the preferences
invalid. Multiple candidates with the same tag and rule key but different
explanations also make the whole result invalid.

Normal no-candidate, no-enabled-rule or no-candidate-hit cases remain
non-automatic. A missing selected target, stale artifact input, Manual
`Unknown` or Manual-fingerprint drift cannot produce `AutomaticEligible`; the
existing result and decision reason codes distinguish those cases. A `Found`
Manual head with the wrong scope, or another structurally inconsistent Manual
result, makes the whole request `Invalid`. Unknown, conflicting, drifted or
noncanonical inputs fail closed without a partial eligibility result.
`AutomaticEligible` means only that the pure eligibility preconditions are
represented in the result; it is not a Grant, receipt, permit, authorization
result or completed tag application. A future real apply must re-read current
Grant, source/restore/revocation generation, the complete target including
lifecycle, and current Manual facts in its real transaction.

This policy has no storage, clock, model, network, Host or mutation behavior.
The fixed source checkpoint `9676C24E` completed limited pure-Application
verification on 2026-11-14. The original Application.Tests graph build used
binding `3B376B59`; its local resource receipt `8BAE3512` records 7,259 inputs
matched before and after the run, SDK exit 0, 0 warnings/errors, and no owned or
outstanding resources. The separate selected-class test used binding
`079B025B`; its local resource receipt `F3C0D0BF` records 7,565 matched inputs,
original tool session `63825`, SDK PID `51604`, all layer exits 0, and
`0owned/0pending`.

The 71,002-byte TRX has SHA-256
`C816EA627715F9A12422D7D82EC5A05383925735E22F5B2B9326A06F43A6E158`.
Its exact class identity contains 15 methods, 6 Facts and 35 Theory rows: all
41 cases passed, with zero failed, skipped or additional cases.
`CompilerInvocationObserved` remains Unknown because the build can legitimately
reuse incremental outputs.

This is limited compile and selected-class evidence only. It does not validate a
real Grant, tag mutation, SQL transaction, Host, product UI or complete I1, and
the earlier 61-case, paused Infra32 and Manual11 scopes are not backfilled. The
runtime receipts and TRX are local evidence and are not included in a fresh
clone; the controller/resource records describe execution, while the primary
reviewer's later independent limited review is separate. The bound runtime used
the historical README SHA-256 `E428EC89`; this post-run section is synchronized
after the original full post and is not retroactively part of the tested input.

## Not implemented or unknown

- Source implementations exist for the generation-control, grant, job and
  manual stores, but none is connected to production DI and all remain NotRun.
  The Job and Manual mapping/reader/Store/Writes/gate sources and the Artifact
  mapping/configuration and bounded atomic publication seam were
  production-compiled; both Artifact and Manual remain
  NotRegistered/NotWired/NotRun. The full `IAnalysisArtifactStore` remains
  absent. A
  proven production
  grant/source-generation or manual append-authority provider, production
  DI/composition, worker, scheduler and product behavior do not exist yet.
- Entity configuration is separate from store registration.
  Generation-control and grant/revoke-ACK entity configurations are applied by
  the current Context, with migration/snapshot source present, but that does not
  connect their stores to production DI. The grant model source is compiled and
  model/snapshot-consistent at the checks above but its migration is not
  applied. The job/transition/ACK configurations, migration source and snapshot
  are production-compiled but NotApplied/NotRun. The
  Manual mapping/reader/Store/Writes/gate exist only as dormant source and are
  production-compiled/NotRegistered/NotRun/NotWired; they have no migration, snapshot
  entry or production append authority. Successful write, CAS,
  revision+head atomicity and unknown-commit retry remain
  DeferredUntilMappingRegistered. The new Artifact row configurations remain
  unregistered with no migration or snapshot; they are explicitly installable
  only by future isolated fixtures or a separately approved registration scope.
- `EfAnalysisGrantPersistenceStore` now implements the complete
  `IAnalysisGrantPersistenceStore` source port. Reads require a retained exact
  managed-space use; new Create/Revoke writes additionally require a separate
  exact-effect write authorization retained through commit. The write source
  performs an initial historical-discovery phase; Create then rechecks the
  current generation and active asset before writing the grant row in a
  protected transaction. Revoke rechecks replay state, CASes the shared
  generation and grant revocation marker, and inserts the immutable revoke ACK
  in the same protected transaction. Its `3159D1F7...` / `23312AC6...` source
  pair compiled in the production `-02` and final 3BBA graphs but has not been
  exercised through SQL or mounted in production. Missing space or write
  authority providers fail closed without a write
- `EfAnalysisJobStore` source implements all nine current `IAnalysisJobStore`
  methods above and is production-compiled/NotRun/NotWired; its migration is
  not applied. Control transitions have no registered authority producer.
  The full `IAnalysisArtifactStore` and `ChangeStateAsync` remain absent. Only
  the bounded internal publication-plus-Complete source seam exists; it is
  production-compiled but NotRun/NotWired. The dormant Manual Store
  source is production-compiled/NotRun/NotWired and has no registered model,
  migration or append-authority producer; its success/CAS/atomic/retry effects are
  DeferredUntilMappingRegistered. Scheduling/workers, product integration and
  real SQL atomicity remain absent.
- The pure grant replay suite passes at the result above, but no persistence
  transaction, current-authority check or durable replay race is established by
  those rules
- The current `CurrentSpaceAnalysisGenerationBoundaryVerifier` is a
  production-compiled ReadExisting consumer for initial `SpaceActivated`
  evidence. It is NotRun, has no production composition, and does not provide
  the still-missing restore/source/revocation advance verifier
- The current space-bound `EfAnalysisGenerationControlStore` is
  production-compiled/NotRun. Its two entity configurations and
  migration/model-snapshot source remain source declarations at this point; the
  earlier Generation model check and this compile are not a new EF model
  verification. The store is not registered in production DI, its migration has
  not been applied, and its guarded reads, atomic Initialize commit and
  live-authority behavior remain unexercised. A new Advance has no real producer
  and fails closed as Unknown
- The grant/revoke-ACK configurations, row/codec sources and corresponding
  migration/snapshot compile and pass the stated model check, and the earlier
  Grant store/write point compiled in production `-02` and 3BBA. The current
  consent-consuming Writes/Store/Validator/Coordinator revision is
  production-compiled/NotRun/NotWired. The migration is not applied, production
  providers/DI are not mounted and no real grant Create/Revoke SQL transaction,
  authority behavior, ledger I/O or Host close behavior has been exercised
- No worker, scheduler, queue claim service or retry/backoff implementation
- No global resource lanes, fairness, concurrency or token-cost budget
- No model download, installation, integrity verification or inference
- No real content, filesystem, OCR, transcription or face-analysis adapter
- No Library, Inspector, Activity or manual-review UI consumer
- No production DI, IPC, buttons, native process or database execution
- No real cross-space authorization source UI or current-grant lookup service
- No same-`SpaceId` in-place restore or durable trusted restore-completion
  receipt
- The current consent-consuming `EfAnalysisGrantValidator` is
  production-compiled/NotRun/NotWired and has no production DI or live
  authority; an
  earlier validator version was production-compiled by 1BA3. No active
  source/restore-generation producer exists, and ordinary metadata edits do not
  automatically advance `SourceRevision`
- The consent-source contracts and pure rules are compiled and their eight
  focused App cases pass 8/8 with zero skipped or additional cases. The 02
  persistence rows/configuration/Context/migration-source/snapshot remain
  production-compiled/NotRun and unwired; the subsequent Grant-consumer
  Coordinator revision is production-compiled/NotRun/NotWired. The migration is
  not applied and no SQL has executed. No production admission gate, current
  consumer, confirmation UI or actual user approval exists; selection capture
  and public DTO construction remain data only, and this result cannot
  substitute for the Infra three NotRun Gates, SQL or product validation
- The current metadata-rule run admission and diagnostic revision are
  production-compiled in the later Job02/Manual graph at admission pin `57260B`
  / `6798B173…`; they remain NotRun/NotWired. The preceding 02 compiler pass
  ended before the 15 tests because its required original test assembly was
  absent; no admission, grant issuance, SQL transaction, validator current-read,
  Host, job, artifact or UI behavior is accepted.
- The source contains EF/LINQ implementations of the declared atomic CAS and
  artifact-publication transaction, and the production graph compiled them, but
  no real SQL provider execution, schema/model validation or atomicity behavior
  is proven.
- No real revocation/current-source race coverage
- No atomic external-content lease with SQLite job/artifact transitions
- No protection coupling for manual-data backup/restore beyond expected head
- No proof that restart recovery, revocation, budget or downstream consumers work

I0 and I1 remain incomplete. The passing suites validate only their respective
in-memory contracts, the deterministic metadata rules, public metadata behavior,
and the ordinary test-host framework/BCL operations described above. The
generation-control production model has compiled and passed a model-versus-
snapshot comparison, but no migration was applied. None of these results
validate live EF/SQLite store execution, a grant provider, atomic durable
claim/publication CAS or generation SQL transactions, a live
active-space/current-generation provider, a live revocation/source race,
workers, scheduler/lane/model budgets, model authorization or inference, real
content access, Library/Inspector/Activity consumers, product UI, native
software launch, or release readiness.
