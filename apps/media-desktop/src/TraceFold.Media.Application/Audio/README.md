# Audio sessions and queues

`AudioSessionHub` retains one application-owned session per admitted space. Views borrow that session across navigation; they do not dispose it when a page leaves. Different spaces retain separate players, queues and progress. A changed live session/epoch or library binding cannot silently reuse an old live session. `CloseSpaceAsync` closes the exact owned session; uncertain release retains it for explicit retry.

The compatible `GetOrCreate` overload with `out bool sourceOwnedBySession` reports ownership of the supplied source access. A newly inserted session owns it; an existing session does not adopt a different fresh access. Passing an alias of that existing session's own access reports true, preventing accidental disposal of a live owned instance. False/creation or binding failure leaves the input with the caller, who must dispose it and retain any unconfirmed cleanup resources. The desktop provider serializes this handoff; the old overload does not implicitly dispose unused inputs.

`IAudioSourceAccessFactory.CreateAsync` is the explicit Infrastructure seam for selecting the actual host DB, admitted space/legacy session and library. `AudioSpaceBinding` is immutable identity/evidence, never an access grant. A LegacyUnassigned binding carries its actual legacy session reference and DB/root identity with no fabricated managed SpaceId. The provider must validate its genuine live owner, selected DB/library, asset metadata CAS and actual source identity before returning `IAudioSourceLease`. Queue commands supply asset IDs/version tokens, never external paths. The lease owns a read-only seekable stream and its access use; it retains uncertain resources if disposal cannot confirm closure.

```csharp
IAudioSourceAccess access = await sourceFactory.CreateAsync(ct);
IAudioQueueProgressStore store = await stateStoreFactory.CreateAsync(ct);
AudioPlaybackSession session = hub.GetOrCreate(access, createWindowsAdapter, store);
await session.RestoreSavedAsync(ct); // Metadata only, paused; never opens or plays audio.
await session.SetQueueAsync(entries, selectedEntryId, ct);
await session.PlayAsync(ct); // Explicit playback intent; observations still determine actual state.
AudioSessionState state = session.GetState();
await hub.CloseSpaceAsync(access.Binding, ct); // Space/application lifetime, not page lifetime.
```

Queues contain at most 512 independently identified entries, allowing repeat assets without confusing entry identity with display ordinal. Reordering an unchanged current entry retains its source lease and measured progress. `MoveOrInsertAfterCurrentAsync` atomically moves or inserts one stable entry immediately after the current entry in the ordered queue; current/next entries are no-ops, shuffle and repeat-one return `Unavailable`, more than one existing entry for the selected asset returns `Ambiguous` without mutation, and a capacity failure leaves the queue unchanged. The current source, measured position and playback state remain untouched. Real Ended observations advance to the next entry. A playback generation ID rejects callbacks from a released/replaced item. Only one source lease is opened at a time; no whole-playlist buffering or periodic fake clock advances progress.

Each session retains one in-memory playback rate for its adapter, defaulting to
`1`. A rate request carries the same opaque target ticket used by guarded
transport: the session rechecks session/space, EntryId, AssetId, metadata version,
selection epoch and playback identity under its command gate before calling the
optional rate adapter. Successful observations publish only the adapter-read
value. The rate path intentionally does not increment transport command revision,
change queue revision, open/release a source, seek, play/pause, or persist the
rate. Consequently a rate request cannot displace a queued automatic advance from
a genuine Ended observation. New sessions and application restarts start at `1`.

`MoveQueueEntryToBoundaryAsync` moves one stable `EntryId` to the visible
front/back under the caller's observed queue revision and the same session
command gate used by other queue writes. It computes the move from the current
queue after store waits, so a later append is not overwritten by an older whole
queue copy. Stale revisions and missing entries do not write. Moving an entry
that is already at the requested boundary returns `NoChange` without a revision
change or persistence request. A successful move preserves the current source,
playback/pause state, position, progress and blocked-entry identities. In
shuffle mode the base visible queue changes while the current stored playback
order is left unchanged.

A trusted Ended event for the current playback ID, queue entry and source version is completion evidence independently of position validity. Invalid/unknown position remains null; if a same-version legal saved position exists, only its Completed flag is updated, preserving its last measured position/duration. With no such position the session does not fabricate a progress record. Thus repeat-one or a later explicit Play after paused restore cannot consume an old unfinished tail merely because the terminal position was unknown. Stale IDs, closed/closing sessions and mismatched source versions cannot complete another record. This does not explain or normalize a Native player's out-of-range measurement.

Application is the only queue authority. `SetPlaybackOptionsAsync` sets Off/One/All repeat and shuffle. Shuffle retains the current entry and stores a complete playback-order permutation; manual Next ignores repeat-one, while a measured Ended repeats that entry in repeat-one. Repeat-all wraps and avoids immediately repeating the last entry at a shuffled cycle boundary. The adapter transports one borrowed source and must not maintain a second MediaPlaybackList queue. `StateChanged` is a no-payload notification so UI can marshal/throttle `GetState` itself; a bad observer is recorded separately in `LastObserverFailure` and cannot break playback or cleanup.

`GetState().Queue` remains the in-process snapshot API. `GetPersistentSnapshot` produces schema-tagged metadata with a stable kind/managed-ID-or-null/data-root/DB/library key, queue/current entry, measured saved progress, repeat/shuffle and playback-order permutation. It contains no live session/epoch/lease capability. `IAudioQueueProgressStore` is minted by Infrastructure for the actual selected host: Load returns its revision and state, Save uses expected-revision CAS (missing state revision 0; saved revisions positive/monotonic). A key or path does not authorize access. `RestoreSavedAsync` validates schema, key, counts, permutation and progress, then restores paused; `RestoreAsync` is the compatible in-process equivalent. Both require explicit Play, and current position/duration stay Unknown until measured. Resume is supplied only after the opened source matches asset/version/SHA/length, never to changed bytes.

When a store is supplied, the first explicit command loads state/revision and metadata commands save current state. Measured progress observations request one coalesced, serialized save, not a progress clock or polling worker. `FlushAsync` is explicit; conflicts/failed or unknown commits remain observable and never adopt a guessed revision or silently retry over newer state. An automatic save failure leaves the in-memory queue authoritative. Close drains player/source resources even if persistence fails, surfaces that failure with the unsaved metadata, and does not mislabel it as successful persistence. The EF/schema owner defines `audio_session_state` (single id 1, revision, payload_json maximum 524288 bytes, updated_at_utc); Application does not create a table or write SQLite.

Snapshot schema 2 can retain per-entry restore Blocked reasons; schema 1 remains readable. Loading blocked metadata stays paused, and Play rejects a blocked entry before requesting source access. This is not a permission/identity bypass: current stable-key matching remains strict. A restore to a new root still needs the backup owner's successful target/mapping transaction to rebind user metadata; unknown mappings must retain their positions/manual options as Blocked rather than being silently dropped, repaired from paths or opened. The actual trusted cross-root conversion/caller is not established by this schema support alone.

`AudioRestoreMetadata.Rebind(original, targetBinding, restoredAssets)` is the pure conversion seam for that backup flow, not an access grant. The caller must verify original source provenance and supply the real successful restore target plus its asset/version map, then persist the result in its trusted target transaction. It preserves queue entry IDs, current entry, repeat/shuffle/playback order and historical positions; mapped asset tokens are rewritten while content SHA/length still guard resume. Missing/ambiguous mappings or changed content retain metadata as Blocked. The helper does no I/O, source opening or playback. This source seam alone does not prove that the backup caller/transaction has been connected or a cross-root D1 run passed.

The Windows adapter owns MediaPlayer transport and apartment dispatch. Application contains no WinRT, SQLite or codec SDK. Prepare must not auto-play; Playing/Buffering/position/duration are adapter facts, and unknown/unsupported codecs do not trigger Play or synthetic progress. The adapter borrows the source stream. Stop must confirm it no longer reads that stream before lease disposal; adapter disposal follows source closure. If the real source accessor is also IAsyncDisposable, Close disposes it to drain resources retained by an Open that never returned a lease. Close cancels pending preparation, then drains resources even if its caller cancels after close began. Stop/accessor/disposal failure is explicit `ReleaseUnknown`, not a successful close or replacement session.

The earlier App 14-case scope passed for its own bound queue/epoch-close code; it did not execute this later repeat/shuffle/persistence/accessor-drain extension. These new paths are source-only and require fresh bindings, affected definitions and independent validation. Infrastructure source/store/DI and music metadata/grouping remain separate consumers, as do the Windows adapter/UI. This source writer has not run a build, tests, codec or playback for this extension.
