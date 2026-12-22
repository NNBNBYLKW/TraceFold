# Desktop audio playback adapter

`WindowsMediaPlaybackAdapter` implements the Application-owned
`IAudioPlaybackAdapter` contract with the Windows `MediaPlayer` stack. The
Application queue remains authoritative; this adapter prepares one leased source at
a time and emits only values read from `MediaPlaybackSession`, `MediaOpened`,
`MediaFailed`, `MediaEnded`, and `SeekCompleted`.

## Ownership and state

- `PrepareAsync` creates the player on the supplied Desktop `IUiDispatcher`, waits
  for the real open/failure event, applies the desired app-player volume/mute and
  verifies the runtime readback before opening the source, applies an optional
  resume seek, and returns `Paused` without calling `Play`.
- Before every `Play`, the adapter reapplies the desired app-player volume/mute to
  the exact current runtime and verifies the readback. A failure or mismatch does
  not call `Play`; the Application session observes the failure and follows its
  existing source-release path. `Pause` does not reapply volume.
- The adapter retains one session-local rate from
  `0.75`, `1`, `1.25`, `1.5`, and `2`. It applies that rate after assigning a new
  source, verifies it after open, and uses `MediaPlaybackSession.PlaybackRate`
  for both writes and observations. Before `Play`, a volume/mute readback failure
  still blocks the call; rate is best-effort and cannot prevent an otherwise
  playable source from opening, playing or auto-advancing. An explicit rate
  request still reports failure instead of success. `Pause` and seek do not
  rewrite the rate. A failed readback reports the actual safe value when known
  and never substitutes the requested value.
  Native `PlaybackRateChanged` publishes a rate-only observation. It uses the same
  current runtime/playback-ID guard but cannot update transport position/state,
  mark progress dirty, schedule persistence or trigger automatic advancement.
- Muting first writes the muted state, then the requested value. Unmuting first
  writes the requested value while still muted, then unmutes. This keeps the
  application player silent across the transition and never changes OS/device
  volume. Volume and mute are per Host runtime facts and are not persisted across
  application starts.
- Every callback carries the current `PlaybackId`. Events from a stopped or replaced
  player are ignored before they can reach the Application session.
- `SeekCompleted` must match both the exact runtime and `PlaybackId`, so a late
  completion from a stopped/replaced player cannot release a newer seek.
- `MediaPlayer.AutoPlay` is explicitly false and `CommandManager.IsEnabled` is
  explicitly false, preventing default System Media Transport Controls commands
  from bypassing the Application queue/session. No `MediaPlaybackList`, manual
  SMTC integration, application queue copy, synthetic clock, codec probe, or
  external path is added.
- `MediaPlayerError.DecodingError` maps to `CodecUnknown`;
  `SourceNotSupported` maps to `Unsupported`; other failures remain `Failed`.
  Position and duration are nullable measured facts, not estimates.
- A current runtime/`PlaybackId` failure settles an in-flight seek with that
  measured failure and remains sticky until Stop/reprepare; later snapshots or
  commands cannot turn it back into an inferred `Paused` state. Old-runtime
  failures cannot settle the current seek.
- `MediaSource` wraps a non-owning stream adapter. Closing the source/player does
  not close the `IAudioSourceLease`; Application disposes that lease only after
  `StopAsync` has closed the player and source.
- A close failure is returned to the existing Application `ReleaseUnknown`
  handling. The exact runtime is retained so the Application close retry can stop
  it before lease disposal.
- Closing uses one-shot resource stages. Once player disposal succeeds, retries
  never read the closed player/session again and attempt only remaining source,
  random-access, or borrowed-stream cleanup. A failed stage blocks dependent
  downstream cleanup until that prerequisite succeeds; successful stages are not
  repeated as fresh proof.

The Desktop adapter has passed isolated direct-adapter WAV and codec runs with
the production `WindowsMediaPlaybackRuntime`, but those runs do not open a product
Host or GUI. Infrastructure now contains the
`IAudioSourceAccessFactory` singleton alias registration and the
`IAudioQueueProgressStoreFactory` wiring. Desktop composition registers one
`AudioSessionHub` and one `AudioLibrarySessionProvider`; the provider uses the
Hub's `sourceOwnedBySession` result to transfer or release the fresh access
unambiguously. The real selected-host source, queue store and product GUI have not
been run. SMTC/panel/media-key behavior and the product Host scenario remain
unverified.

## Library and mini-player UI

`AudioPlayerViewModel` is the Desktop projection of the application-owned session.
`IAudioLibrarySessionProvider` is the one Desktop-facing seam. Desktop
composition must adapt it to the Application-owned source-access/store factories,
`AudioSessionHub` and the Windows adapter. The registered Desktop provider
serializes session creation, verifies both factory-created bindings match, and
releases only a fresh access that the Hub reports as caller-owned. A failed
release remains visible as `ReleaseUnknown`; the exact access and gate are retained
so a later Dispose retries the same object, and only confirmed cleanup completes
the provider. The provider never creates a second player or queue.

Selecting an audio library item presents actual technical artist/album metadata
returned by `LibraryAssetDetailsDto`. Playing it sends the displayed Audio assets
to `AudioPlaybackSession.SetQueueAsync`; the Application queue remains the only
playlist authority. The mini-player consumes `AudioSessionState` for
play/pause/seek, next, previous, repeat, shuffle, current-entry selection,
queue move/remove, application-window volume/mute, playback speed and one explicit
clear-queue action. The rate menu is disabled until the exact current source is
prepared and its published playback ticket is usable. Choosing a rate does not
play, pause, seek, restart/open the source or change the queue. The Library audio
inspector also provides an explicit Play next action. It is disabled in shuffle
and single-track repeat, moves an existing stable entry once or inserts a new
entry after the current entry, and treats current/next selections as no-ops.
It preserves the current source, position and paused/playing state; a full
queue rejects a required insertion without mutation. Clear is enabled only for
an already-created, nonempty, non-closing current-session snapshot; after
entering the shared command gate the same session is rechecked and
`SetQueueAsync([], null)` is called once, without creating a session, opening a
source or starting playback. Queue clearing follows the existing per-entry
contract: it stops/releases the current source, removes progress and blocked
facts only for entries no longer in the queue, and leaves repeat/shuffle, files
and other spaces unchanged. A release failure retains the queue and reports
`ReleaseUnknown`; an in-memory clear whose save is Failed/Conflict/unconfirmed
keeps the empty mini-player visible with an explicit not-saved message instead
of claiming durable success.

The Library batch bar exposes Add to playback queue only when at least two
selected rows are currently available Active Audio entries. It captures exactly
those rows in list/query order, including selected rows already loaded across
multiple pages, validates each AssetId and MetadataVersion
against the current audio snapshot, and sends one `AppendQueueEntriesWithOutcomeIfAsync`
batch through the session command gate. Missing, stale or mixed selections and
capacity overflow after deduplication write nothing. Existing entries keep their
positions and metadata; an empty queue becomes a paused first item without
opening a source or starting playback. UI generation checks reject same-count
replacement, refresh, relevant metadata activity, page stop or a later selection;
only the current exact selection may publish added/duplicate/empty-queue status.

The mini-player's observable position/duration are
real session facts and do not use a synthetic timer. With a current track, an
unknown or invalid position or duration is shown independently as `--:--`;
a measured `TimeSpan.Zero` remains `0:00`. Without a current track the compact
player keeps its existing `0:00` defaults. Missing source, unsupported
format and codec failures remain visible bilingually instead of being converted
to a successful paused state. If the app starts before directory setup completes,
transport startup remains interested without busy-looping. The first successful
explicit playback of a legal same-Host session restores VM transport readiness,
and the controller then initializes the main-window bridge once and publishes the
current item/state. Initialization failure remains visible and is not retried on
every playback tick; shutdown seals the controller so late readiness events
cannot restart it.
An entry restored from unmapped content remains an explicit `Blocked` /
`RestoreUnmapped` state: transport is disabled, the bilingual explanation remains
visible, and the queue row can still be removed without pretending playback worked.
When the visible Audio library exceeds the Application queue's 512-entry safety
limit, Desktop builds a contiguous bounded window in library order. It keeps the
selected track and as many following tracks as fit, then fills any remaining
capacity from earlier tracks; the UI reports window count, visible total, and
capacity. It neither raises the Application limit nor silently drops the selected
track.

The queue flyout also has an explicit title/artist/embedded-song-title lookup over the already
resolved bounded `QueueRows` snapshot. It does not use the visible Library page,
start a database lookup per keypress, probe media, or poll. One submission
returns at most 20 matches in original queue order, with the one-based visible
queue position and full queue `EntryId`. The old display-name, artist and album
match and the independently validated embedded title match are alternatives;
they are never concatenated into a cross-field hit. Matching rows retain the
display name and artist/album and show the embedded title separately when it is
available, including when artist or album is absent. Selecting a result only
scrolls and focuses the original row; it does not change playback, seek, queue revision,
order, source ownership or progress. Locating feedback also includes the
embedded title when available. Editing the query, changing queue
membership/metadata generation, clearing the queue or replacing the session
discards prior matches and cannot focus them in a newer queue.

Each result also has an independent keyboard-accessible `Switch to this track`
button. Activating it binds the exact displayed result object, queue entry,
session and `QueueRevision`; it does not use the result-body locate action,
focus the queue row, or choose by display name or index. Already-current
results are disabled and no-op. Query replacement (including an equal-looking
round trip), more-page additions, row rebuilds, removal/reordering, host
shutdown and late queued requests are rechecked at the VM and session command
gates. Rejection occurs before command-revision, store, source-release or
automatic-save work; after acceptance, a later query edit does not roll back
the selected track. The commit uses the live Playing/Buffering state, so the
paused/playing transition matches the existing queue-row behavior while queue
order, volume and playback rate are preserved.

The Library audio inspector distinguishes the user-facing display name from the
embedded `Song title`. The latter is read only from the first audio stream's
`title` tag or the container `title` fallback, with its real ffprobe origin; it
never replaces the display name, actual filename, queue identity, or SMTC title.
An explicit `NamesAndMusicTags` Library search also matches that verified title
on SQLite so a title-only track remains locatable without changing the default
name scope.

The collapsed mini-player also shows the embedded title as a separate,
localized line only when the current queue entry's trusted title is non-empty
and differs from its display name. The line is driven by the current
`EntryId`-resolved `AssetId` and expected metadata version, is single-line
ellipsized with the full title in its accessible name and tooltip, and keeps
the primary display name, artist/album, status, SMTC, playback, progress, and
queue contracts unchanged. Missing, equal, unknown-origin, loading, and stale
values do not occupy a line.

A restored queue can initially appear as unknown while its bounded metadata
request is still running. An explicit lookup during that window reports that
metadata is loading and retains only the current session, queue identity and
submitted query; when the metadata is available it reruns that query once.
Known matches remain browsable, pageable and locatable while other rows are
still unresolved. Input, query, queue or session changes discard the deferred
lookup. If metadata finishes unavailable or incomplete, the UI ends the loading
state, keeps any confirmed matches and explicitly marks the result scope as
incomplete; with no confirmed match it says matching cannot be confirmed
instead of claiming zero matches. A visible Library row can update queue
metadata only when its metadata version equals the version expected by the
current queue entry, so an older visible-page observation cannot overwrite the
current queue lookup data. Same-version sparse data cannot erase a known title;
a newer metadata version with no valid title cannot revive the old title.

The same bounded queue-metadata projection includes a known positive
`DurationTicks` value for each `AssetId`. Queue rows render their original
media duration per stable `EntryId`; duplicate entries for one asset remain
distinct and count separately. A missing or non-positive duration is shown as
`--:--`. Row durations and the queue summary truncate to completed whole
seconds. The summary sums every known row exactly with `Int128` before that
single truncation and explicitly
reports how many rows remain unknown. An all-unknown queue never presents
`0:00`, and an empty queue clears the summary. Current position, playback rate,
shuffle order, visible-library paging, and every playback tick cannot change
these persisted-media durations. A cold restore may publish unknown first,
then refresh after the existing bounded metadata query completes; same-version
sparse values merge without erasing a known duration, while a different
metadata version or Space cannot supply one. No extra query, media probe,
persistent field, table, or migration is added. A complete missing row
invalidates that requested lookup value. An explicit returned row replaces its
display and text facts; only a missing or non-positive returned duration may
reuse a known positive duration from the same version.

The clear-queue implementation has passed a normal Release/x64 build of the four
production projects with zero warnings and errors. A separate background harness
uses the current production `AudioPlayerViewModel` / `AudioPlaybackSession` method
bodies and real semaphore with synthetic source, playback, CAS-store and string
ports: 13/13 clear cases passed, plus 1/1 for a valid late Ended observation after
confirmed clear. It does not instantiate the generated RelayCommand, WinUI, a real
Windows media transport, SMTC, SQLite or the product GUI; those end-user paths
remain unverified.

At application shutdown, `AppShutdownCoordinator` closes the `AudioSessionHub`
before the Host and before App releases a managed/legacy Space admission. A failed
or uncertain Hub close prevents that release and is reported as an incomplete
shutdown. Real Library playback, Windows player startup, SMTC behaviour and the
visual mini-player remain unexecuted until an authorized runtime scope exercises
the already-registered Desktop provider/Hub with the real selected-host source,
queue store, adapter and codec chain.

## Windows API references

- [Play audio and video with MediaPlayer](https://learn.microsoft.com/windows/apps/develop/media-playback/play-audio-and-video-with-mediaplayer)
- [MediaSource.CreateFromStream](https://learn.microsoft.com/uwp/api/windows.media.core.mediasource.createfromstream)
- [MediaPlaybackSession](https://learn.microsoft.com/uwp/api/windows.media.playback.mediaplaybacksession)
- [MediaPlayerError](https://learn.microsoft.com/uwp/api/windows.media.playback.mediaplayererror)
