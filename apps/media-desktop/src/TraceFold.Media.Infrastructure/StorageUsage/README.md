# Current-space storage metadata

`FileSystemStorageUsageProbe(IStorageUsageTargetProvider, IVolumeSpaceReader)` implements
`IStorageUsageProbe.ObserveAsync(StorageUsageBudget, CancellationToken)`. Construction performs
no I/O. `StorageUsageService.RefreshAsync` is the public refresh entry; callers supply neither
paths nor a space ID. The target provider belongs to the selected Host. This probe does not
load `DirectorySettingsService`, initialize settings, bind roles, query a catalog or acquire
writer claims. A target DTO is configuration for observation, not an OS or W1 capability.

Read-only has two layers here. The filesystem scanner reads metadata only; it does not read file
contents or create/write files. Before scanning, the injected target provider may open the
existing current-Host SQLite database to read settings contents. Normal SQLite locking and
WAL/SHM bookkeeping can involve filesystem writes even for a read-only business operation.
The transitive `ObserveAsync`/`RefreshAsync` contract therefore forbids business-record/main-DB
writes, missing-main-DB creation, role binding and cleanup; it does not promise no DB access,
no content read or zero filesystem writes. The actual journal mode of a running Host is Unknown
until observed. This module neither requests `immutable=1`, changes live journal mode, deletes
sidecars, alters ACLs nor installs a custom VFS to suppress normal bookkeeping.

The nine roles are Inbox, Library, Work, Logs, Software, Cache, Database, DatabaseWal and
DatabaseShm. Software and Cache are separate descriptor directories; absent legacy contracts
remain NotConfigured. Each role has a separate row. Identical normalized paths share one scan
and retain all roles. Lexically nested paths have overlap annotations and separate observations.
There is deliberately no combined total. Path keys do not identify physical aliases or hard links.

Lengths are logical file lengths, not disk allocation, compressed size, unique physical bytes
or reclaimable space. DirectoryCount includes the observed root directory. Database, `-wal`
and `-shm` are independent file-metadata rows; they are visited before recursive directory work.
The scanner does not open, checkpoint, create or migrate a database for those metadata rows;
this is separate from the provider's settings read above. Volume capacity and available space
use the existing `IVolumeSpaceReader` and remain separate from logical role bytes. A failed
volume query returns unknown capacity, never successful zero. Volume keys are observation keys,
not proof that drive-letter and volume-GUID aliases refer to different physical volumes.
Windows root lookups share a case-insensitive cache, while DTO keys are opaque ordinal values.
Every observation uses the cached volume record's exact Key, including when role paths use
different drive-letter casing. This reconciles references without asserting physical aliases.

Enumeration is explicitly top-level, with `IgnoreInaccessible = false`, `AttributesToSkip = 0`
and no special directories. The probe controls each descent, includes Hidden/System entries,
checks ancestors and entries for reparse points, and skips observed links without descending.
Denied or missing branches, changed metadata, skipped links, overflow and limits retain a
Partial observation or Unknown/Missing/Unreadable with nullable values. An empty, completely
observed directory can report zero; an unreadable or unobserved directory cannot. Errors use
stable codes, with no raw exception message in the DTO.

File metadata is explicitly refreshed and compared around an observation; directory metadata
is checked again after enumeration. This is a non-atomic measurement of a mutable filesystem.
Concurrent changes can make observations stale; unchanged timestamps are not proof of a stable
tree. These BCL path/attribute checks are not an atomic sandbox against hostile path replacement,
nor an identity or writer grant. This slice observes local drive/volume paths only; UNC paths
are Unknown and do not initiate share discovery.

The limits apply across a refresh. File and directory counts, a bounded number of entry attempts,
depth and elapsed time are checked between operations. Partial numbers are cumulative observed
values, not a complete current total. Limits are soft checkpoints, not a kernel-I/O deadline.
The probe awaits one worker and retains its gate until the provider, enumerator and volume reads
have actually ended. Cancellation stops dispatch at the next checkpoint, joins in-flight work,
then propagates the caller's cancellation. It never races a timeout against abandoned work.

`FileSystemStorageUsageProbeTests` passed 21 cases / 20 methods (19 memory-only facts and one two-row theory):
shared/nested targets, mixed-case volume-key references through the actual service, distinct
requested volume roots remaining separate, sidecars,
missing/denied/unknown targets, skipped fake links, changing metadata, enumeration failure,
overflow, file/directory/depth/time limits, cancellation join, precancellation, unknown volumes,
invalid/network paths and explicit enumeration options. No test discovery or constructor does I/O.
`StorageUsageOwnedTests` passed its one fact / one method. Inside its body only, it creates a fresh
workspace `.cache/tmp/storage-usage-owned-<GUID>` tree and eight plain fixture files, including
database-named sidecars and Hidden/System files. It uses real metadata and DriveInfo, checks
shared and nested roles, and verifies file lengths/times/attributes remain unchanged. All fixture
leaves are retained on success and failure. It creates no links, changes no ACL, opens no SQLite
connection (its target provider is a fixed DTO fake), and uses no SID, W1 namespace, Host,
process, network or GUI. Link and denied-access branches were exercised only with controlled fakes.

The separate `CurrentHostStorageUsageTargetProviderTests` passed eight cases / eight methods.
They cover trusted role projection, managed Software/Cache separation, legacy NotConfigured
roles, absent or failed settings, cancellation, no creation of a missing main database, and
preservation of the tested existing main-database bytes. Their SQLite schema/seed/read setup
uses fresh owned fixtures; their cleanup is limited to those fixtures. The metadata-owned tree
above is retained. Actual journal mode and WAL/SHM or lock
bookkeeping changes were not measured and remain Unknown: these results do not prove that
every SQLite mode is free of sidecar changes. They also do not establish real Host lifecycle,
production paths, W1 admission, hostile path-race protection, GUI behavior or complete D5 acceptance.

The enumeration defaults and metadata cache behavior are documented by
[EnumerationOptions.IgnoreInaccessible](https://learn.microsoft.com/en-us/dotnet/api/system.io.enumerationoptions.ignoreinaccessible?view=net-10.0),
the [.NET runtime implementation](https://github.com/dotnet/runtime/blob/v10.0.11/src/libraries/System.Private.CoreLib/src/System/IO/EnumerationOptions.cs),
and [FileInfo](https://learn.microsoft.com/en-us/dotnet/api/system.io.fileinfo?view=net-10.0).
This module supplies no cleanup, migration, cache eviction, background poller or storage-write API.
