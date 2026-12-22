# Current activity and processing history

`ICurrentActivityService.RefreshAsync(ct)` explicitly reads the current Host's existing `IBackgroundWorkSummaryStore` and `IInboxQueryService`. `CurrentActivityService(inbox, summary, limits?)` is inert and stateless. The API accepts no SpaceId, database path, external source path or command capability. The page cancels a superseded refresh when refreshing again or changing Host; there is no timer or new worker in this component.

`CurrentActivitySnapshot` keeps two scopes separate:

- `Summary` is the existing background store's queued/running/interrupted/failed processing counts and recovery/cleanup-pending ingest count. These queries can include items absent from the visible Inbox list.
- `Rows` are the latest task observations discoverable through visible Inbox cards and their subsequent details. The existing Inbox query excludes Completed and explicit-comic-folder grouping, selects the latest processing attempt, and `ToRecovery` selects only RecoveryBlocked/CleanupPending operations. It does not project active ingest operation identities for Ingesting items. This is neither a complete task inventory, coverage of all running ingest operations, nor task history. Empty rows do not prove the application is idle, and counts are never converted into invented rows or rewritten to match the list.

Summary, cards and details are separate sequential reads, not an atomic snapshot. A changed detail supplies its own latest card identity, name, state and metadata version; the aggregate does not keep the old search card's job as current. A missing detail can mean disappearance or a changed query scope. It is an Unknown observation, not proof of deletion or completion. A failed detail also produces Unknown with a stable observation code, while other items continue. A detail for another Inbox identity is rejected.

A row's stable task key is `(CurrentActivityKind, JobId or OperationId)` from the actual DTO. `InboxId` remains a separate navigation subject. If this read projection cannot confirm a task identity, the row has a null key and Unknown state; the service never substitutes InboxId or generates a task ID. `MissingTaskIdentity`/`activity.missing_task_identity` means **当前查询未确认任务身份**, not that the database has no task. In particular, Ingesting remains an Inbox observation awaiting identification; no active OperationId is inferred from the absent recovery DTO. Conflicting ownership of the same typed key by different items also becomes Unknown. Processing and ingest keys may have the same GUID without being the same task. Inbox metadata versions are returned facts, not processing/ingest CAS tokens or authorization to mutate. Consumers re-read details and use existing command guards when navigating to existing actions.

Queued, running, interrupted and failed processing observations retain the actual `ProcessingSummaryDto`, including step/error/retry facts. Recovery-blocked and cleanup-pending observations retain the actual `RecoverySummaryDto`, including blocked-from stage, cleanup attempt count and next scheduled attempt. No retry/cancel/ingest/recovery command is implemented or invoked here. Terminal processing success/cancellation and non-pending ingest stages are not listed as current task history. If Inbox state still indicates work but the corresponding current task cannot be identified, it remains Unknown; an unrelated old processing result does not hide a missing recovery identity.

`ProgressPercent` is nullable: only actual processing percentages in 0–100 are exposed as progress. Out-of-range values remain unchanged in the original Processing DTO for diagnostics, but displayed progress becomes unknown and the snapshot is partial; no value is clamped or invented. Recovery has no numeric progress contract. Backend error codes are retained, while read failures use stable `CurrentActivityIssueCode` values without exception messages or private paths.

`InboxStatus` and `SummaryStatus` distinguish successful reads from failed ones. A failed summary is null, never zero counts; a failed Inbox has unknown `HasMoreInboxItems`. Issues and `Status` distinguish Succeeded, PartiallyFailed and Failed. Succeeded means the scoped reads completed, not that they cover every background task. Caller cancellation propagates as `OperationCanceledException` instead of returning a partial or empty success. An upstream cancellation without caller cancellation is a failed read.

`CurrentActivityLimits.InboxDetails` defaults to 100, allowed range 1–500. Detail selection first prioritizes cards with actual queued/running/interrupted/failed Processing evidence or Inbox state ProcessingQueued/Processing/ProcessingInterrupted/RecoveryBlocked/CleanupPending/Ingesting/Failed. Ordinary drafts cannot consume the budget ahead of these observations merely because their names sort first. Within each evidence tier, display name (OrdinalIgnoreCase, then Ordinal) and Inbox ID provide stable selection. Card evidence only prioritizes a read: subsequent details can still change state or fail, and it does not grant or fabricate a task identity. `HasMoreInboxItems` reports omitted Inbox cards, including cards with no current task; it is not a task pagination cursor or proof that every active task was read. If activity candidates alone exceed the budget, some still remain uninspected. The existing Search can materialize all Inbox cards and processing navigation data, and detail reads can load source/metadata data or check preview file existence. The aggregate sorts the returned cards too: the detail-call budget does **not** bound SQL scans, initial materialization, memory or latency. There are at most two returned observations per selected item. Output priority is recovery-blocked, cleanup-pending, failed, interrupted, running, queued, unknown, followed by display name, Inbox ID and typed key. No creation time or task timestamp is fabricated for sorting.

Application DI wiring and Infrastructure integration definitions are not
defined by this source unit. Desktop owns explicit refresh/cancel/navigation,
status labels and the scope explanation; it must not present wider summary
counts as the number of visible rows. The App definitions use supplied
tasks/DTOs only, with no FS, SQLite, Native, Host, scan or worker execution.
The normal Release production build result is compile evidence only; it does
not prove GUI behavior or full D4 acceptance. Existing source evidence, audio
candidates and stopped package/ACL actions are unaffected.

## Processing history

`IPreprocessingHistoryService.ReadPageAsync` is a separate read-only API and does
not change either current-activity source. The provider port reads the current
Host's persisted `processing_jobs` attempts left joined to their stored
`processed_outputs`; callers cannot supply a path, SpaceId, database or Host.
The row contract preserves the actual real JobId and the raw stored job identity,
the nullable stored `processing_jobs.inbox_item_id` relation and a nullable
current read-time Inbox display label from `inbox_items.actual_filename`, all
stored attempt states plus Unknown, enqueue/start/finish observations, stored
output relative path/size/time/hash/duration/flags/valid marker, and stable issue
codes. The display label is not a submission-time snapshot, is never invented
from JobId/path probes/old commands, and grants no navigation by itself. A
separate nonempty stored `InboxItemId` is the only navigation identity; it is
passed as an exact ID to the current-space Inbox selector and is never replaced
by the label, JobId or a path. Output data is not a filesystem existence or
readability claim.
When output is null but the row reports `InvalidOutput`, the UI says the output
is unknown or invalid; "not present" is reserved for a null output without that
issue.
The label remains display evidence for failed or cancelled attempts even when
no stored output exists; a missing label stays Unknown.
The provider makes no indefinite-retention, complete-inventory or stored-output
availability guarantee.

`FindByInboxItemIdAsync` is a separate bounded read for one exact stored
`processing_jobs.inbox_item_id`. It accepts only that GUID and a maximum from
the App limit, not a display label, path or JobId. Results are ordered by
descending persisted attempt number, then normalized enqueue UTC, then raw
JobId text, with one extra candidate used only for `HasMore`. The service
accepts at most 50 rows and revalidates every returned Inbox identity, duplicate
Job identity and row shape. It never claims a retry lineage: the result is
"processing history for this Inbox item", and a same-name row with another
Inbox ID is excluded.

`ReadInboxItemPageAsync` is the additive continuation surface for the same
exact Inbox identity. Its first and later pages default to 50 rows. The opaque
cursor binds the service instance, Inbox GUID, original stored attempt integer,
optional normalized UTC ticks and exact stored JobId text. Display fallback is
not a cursor key: a non-positive integer attempt may display as Unknown while
the raw integer continues the SQL order, and a diagnostic non-GUID stored row
text remains usable only as an opaque BINARY continuation key. If the stored
attempt cannot be read as an integer, the page reports
`processing_history.inbox_continuation_unavailable`, keeps the returned rows and
does not mint a false cursor. Empty/whitespace identities, duplicate identities
or rows whose order cannot be established fail explicitly. The legacy
`FindByInboxItemIdAsync` 50-row contract remains available for callers that do
not request continuation.

`IPreprocessingHistoryOutputLocator.TryAcquireAsync` is the separate,
explicitly triggered location contract. Its request carries the clicked JobId,
InboxItemId and the displayed stored `PreprocessingHistoryOutput` as a stale-row
token; it accepts no caller path, database, SpaceId or command. Acquisition uses
one no-tracking SQLite query for the current `app_settings` row, exact
Succeeded job/inbox, production plan and current `processed_outputs` row whose
`active_inbox_item_id` is that Inbox and whose valid marker is still true. A
Succeeded job's own active-inbox marker is null and is not used as the output
currentness test. When the Infrastructure container has a current-space
`IDirectorySettingsBoundary`, the three persisted paths are checked through that
boundary; the DirectorySettingsService role-binding path is not used by this
read-only locator.

The output must be the production safe leaf
`.tracefold/processing/<JobId:N>/<plan output filename>`, where the stored plan
output filename must already end in `.mp4`, with the stored relative path, plan
filename, request facts, size, exact write time, SHA-256, duration and media
flags all agreeing. The locator retains a read-only file
handle and no-delete handles for every path component from the drive or volume
root through Work, `.tracefold`, `processing` and the exact job directory. Every
component is opened with `FILE_FLAG_OPEN_REPARSE_POINT`, directory list/read
attributes access and a share mode that excludes delete; reparse points are
rejected. The retained Windows file/directory identities must remain on the
same volume. The lease exposes only `FilePath`, `DirectoryPath` and
`RevalidateAsync`. Acquisition performs the one full SHA-256 read from the
retained file handle. Revalidation repeats the current Host/settings/job/output
authority once, reopens the original path chain to catch drive aliases, and
checks the same retained file/directory identities, length and exact timestamp;
it does not reread and rehash the complete media file. Any mismatch returns
false. It never calls `LoadValidatedOutputAsync` and never changes `IsValid` or
an active marker.

The selected output file's `FileShare.Read` lease prevents ordinary byte
writes, deletion and path replacement while it is held. Directory handles
intentionally allow shared write but exclude delete/rename of each controlled
ancestor. This is not an absolute sandbox against noncooperating filesystem
activity. The caller must revalidate immediately before the Windows handoff,
after WinRT resolves the parent and file, and must also verify that the selected
page/row, current controlled root and exact job are still current. The same
UI-write lease and window lifetime cover resolution and the single folder-only
launch. The caller disposes after the handoff. No guarantee extends after the
shell or launcher has received the target. This source checkpoint establishes
the App/Infrastructure API and implementation, not a Desktop command, Explorer
interaction, GUI result or human acceptance.

Requests default to 50 rows and are limited to 200. Cursor pages bind to one
service instance and explicitly separate known enqueue-time rows from Unknown
enqueue-time rows. Known rows require normalized UTC ticks and the original
database raw JobId TEXT; Unknown rows require the raw identity alone. `HasMore`
comes only from the provider's page-size-plus-one read. It is neither an
aggregate count nor an atomic snapshot. Invalid identities, timestamps, state
or metadata remain reachable with explicit issues where representable; an
invalid or noncanonical raw JobId key, duplicate identity, phase regression or
invalid cursor fails rather than creating a command identity or an empty
success. Unknown enqueue-time rows remain reachable and ordered by their raw
identity. Concurrent changes may affect later pages, so refresh restarts.
`LIMIT pageSize + 1` bounds returned rows only. Provider-side UTC
normalization and ordering may scan the database; this contract makes no
scan-count, CPU, memory, latency or SLA guarantee.

The request may carry one result-state predicate. The provider binds it with
the cursor and applies it inside the candidate SQL before `LIMIT`, so filtering
is across persisted history rather than only the rows already displayed. A
cursor from a different state is invalid. The Desktop page clears its old
snapshot when the user changes state and ignores any prior request that
returns after the new generation.

The Desktop page keeps current activity and processing history as separately
loaded sections. Processing history has explicit initial load and load-next
commands, loading, empty, error, Unknown/Partial coverage and live end states.
The App/Infrastructure checkpoint adds the stored-output locator above; Desktop
output-opening behavior is a separate consumer change. This history service
itself has no startup query, timer/polling, task retry, cleanup, cancel-work or
output-open command. A history row exposes "Open linked Inbox item" only when
its stored `InboxItemId` is nonempty. Before navigation, the ViewModel requires
the Activity page, Ready Host and the exact still-loaded row instance to remain
current; it then calls the production search-navigation adapter with only that
ID. The adapter takes the UI-write lease, flushes registered editors and asks
the current-space Inbox selection logic to select that exact ID. A missing
target leaves the Activity page and shows the existing unavailable-target
status. The action's localized accessible name includes the action, Inbox
display evidence and job identity. While awaiting the adapter, history
navigation subscribes to the Shell's `StartupState`, immediately rechecks
Ready, and cancels its linked intent if that same Shell leaves Ready.

After the current Ready startup load completes, the Inbox page reprojects the
VM's selected IDs onto the current card instances only while that page lifetime
is still current. Matching grid instances are not rebound. The existing picker
controls receive current Author/Series/Tag values only when the selected card,
Inspector and Metadata owner all identify the same Inbox item; this projection
does not call selection writeback, taxonomy-apply, flush or edit/save behavior.
Visual highlighting is not evidence that UI Automation exposes a Selected
property.

A history refresh/load, row replacement, page unload or shutdown invalidates
the page-bound navigation before a waiting operation can publish or switch
pages. When a current-activity or history-row navigation is admitted, its newer
shared intent cancels the previous intent. A history action is rejected while
that history operation slot is busy; it does not force replacement or install
an intent. A replacement operation can therefore discard a stale row or a late
completion. A missing target or failed
flush from a current-activity row cancels that page's in-flight work. The same
failure from a history row ends only its history operation, so a parallel
current-activity read is not canceled. Neither path marks the page unloaded;
only a real page unload or shutdown closes that page-active gate. Once Inbox
selection starts, its existing semantics may reset the
search text, filters, prior selection and batch summary before a missing target
is detected; therefore a failed navigation can leave the Inbox model changed
even though the visible page remains Activity. Successfully flushed metadata is
not rolled back if a later target lookup fails. If several metadata editors are
flushed, earlier successful saves also remain effective when a later save
fails, and the adapter stops before target selection. Details display, refresh
and paging never navigate. A navigation-style page unload invalidates both
current-activity and history generations, cancels page-bound operations and
suppresses late publication without setting the permanent closing fence or
sealing the history service. Only the real shutdown/D2 closing path consumes
the page and seals history admission.

The Desktop closing entry is
`ActivityPageViewModel.CloseForShutdownAsync`. Its `BeginClosing` step first
sets the permanent closing fence, cancels current-activity and history page
operations, then seals history admission. The page starts the history close
and awaits the original page/query tasks asynchronously without synchronously
blocking the caller; the history service waits for those query tasks,
reconfirms the provider seal, and waits for retained query and store resources
to close. Caller cancellation or
timeout alone returns an unconfirmed observation; it never claims that query
cleanup ended. The additive
`IActivityPageAsyncShutdown.CloseForShutdownAsync` shape complements the legacy
`IActivityPageShutdown.BeginClosing` API. Production DI must resolve a real
history service; the optional Desktop ViewModel constructor remains
compatibility only. Concrete persistence, DI registration, AppShutdown normal
close and D2 wiring now exist.

The original linked-history-row navigation increment completed a normal Release
build of the four production projects with 0 warnings and 0 errors and produced
the new Desktop DLL plus newly generated ActivityPage/XBF/PRI outputs. The
subsequent Inbox-page repair build also completed all four production projects
with 0 warnings and 0 errors. That repair build produced a new Desktop managed
DLL, while the apphost and generated XBF/PRI outputs remained byte-identical to
their pre-build bytes. Neither build ran an automated test, SQL, Host or
foreground session.

Two cases were then exercised within one Ready product session against the same
isolated synthetic space, with an editor having no pending changes; both passed.
In the positive case, the second of two same-filename Inbox rows was visibly
highlighted immediately and after settling, the first failed row stayed plain,
and the Inspector author terms contained the preset unique author. The UI
Automation selection array was empty, so no Selected-property claim is made. In
the missing-target case, a Completed target left the visible page on Activity
and showed the existing unavailable-target message. That product session closed
normally, exited 0 and left the writer registry empty. This evidence covers only
target positioning and the missing-item prompt in that same isolated sample with
no pending editor changes; it does not cover dirty-editor writes, user-database
query capability, a real user Space or a broader foreground/visual matrix.

The earlier first-run Failed/Passed evidence remains separate and is not
reclassified.

Current isolated runtime evidence includes four SQLite-provider Facts across
freshly created and migrated synthetic fixtures. A two-database isolation
case rejects a cursor from another service. The cases distinguish a missing stored
output record from valid stored metadata whose physical file is absent. Two
no-window Desktop shutdown Facts use a real background `IHost` and production
history/shutdown participants. Normal Stop remains pending until the gate is
released; D2 first returns Blocked, then a confirmed retry still rejects the
real close precondition without ACK, and only the synthetic ACK reaches the
real stopper after SQLite/store close; Host stop and dispose follow.
The source lease and handoff ACK are synthetic fixture inputs; the source-close
precondition and `DesktopHostStopper` path are real. The shutdown gate holds a
real SQLite connection after `Open` and before `ExecuteReader`, so it proves
lifecycle ordering around that point but not actual reader execution or
cancellation in the middle of a SQLite command. Real W1 locking/namespaces,
space migration, a production desktop instance in a real user Space, a broader
foreground/visual matrix, real user databases and full D4 acceptance remain
unverified. The normal
four-project build is separate from those existing `4/4` SQLite-provider and
`2/2` isolated Desktop-shutdown Facts; all six bindings remain unchanged. See
[Current activity and processing history](../../../../../docs/development/current-activity.md)
for the exact current coverage and limits.
