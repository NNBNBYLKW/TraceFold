# Selected-host audio access and durable state

`AudioSourceAccessFactory` captures the actual host context factory, canonical
`AppDataPaths`, settings consumer and the same admitted managed/legacy parent.
Construction does not read a profile, SID, registry, database or source file.
`CreateAsync(ct)` and `OpenAsync(AudioAssetReference, ct)` accept no caller file
path, namespace, key or fabricated binding. An immutable `AudioSpaceBinding` is
receipt data, not a source grant.

The internal Spaces bridge accepts only this coordinator's private live parent,
checks its registry/namespace tuple, descriptor when managed, exact DB layout,
physical root and current Library role, and retains a counted use plus identity
guards. It does not create a TemporaryWork/LibraryIncoming directory to read
audio. A library-role epoch change or parent disposal revokes further reads.
The host must drain audio before disposing its parent lease.

Open reads an Audio asset from that selected DB, checks metadata CAS, rejects
unsafe relative paths/reparse points, verifies the physical Library ancestry,
and opens a read-only seekable file with write/delete sharing denied. Its actual
length and incremental SHA-256 must match the row; the row is re-read after
hashing. No full-track or playlist buffer and no invented content version is
used. ContentType is only a hint; only the playback adapter can report codec,
duration or playing state. The adapter borrows Content; the source lease owns
confirmed closure. Unknown stream/use close retains the same resources for
explicit retry and returns ReleaseUnknown, never a successful close/replacement.
Access objects are IAsyncDisposable so failed Open resources can also be drained.

`AudioQueueProgressStoreFactory` resolves the same actual source factory, then
captures a fixed host Binding. It uses the selected DB's existing
`audio_session_state` row id 1; schema/entity/migration and DI belong to the EF
owner. The store never creates or migrates a database. Missing row means revision
0. Standard parameterized transactions compare the expected revision; only a
confirmed commit returns Saved with a positive monotonic revision. Unknown
commit errors propagate without an invented successful revision.

`AudioStateCodec` bounds metadata to 512 entries and 524288 UTF-8 bytes, requires
the current schema-2 fields (while reading legacy schema 1), rejects duplicate/unknown fields, checks the playback-order
permutation and versioned progress, and freezes its returned collections. The
only durable identity is `AudioPersistentSpaceKey`; no live session, lease,
epoch, player or access capability is serialized. Load does not open or play a
source. Application restores paused, and measured saved progress is applied
only after a later source lease matches its version/hash/length. BlockedEntries
contain bounded fixed reason codes for queue members; unmapped/changed restore
entries stay blocked. A confirmed save emits schema 2 without inventing a live use.

An old root/space key produces `audio.persistence_restore_mapping_required`
and preserves the raw row. It is not an assertion that D1 migration is
unsupported. The separately trusted successful D1 restore plan/result and pure
snapshot mapping must rebind target metadata; arbitrary key/path DTOs cannot
authorize source access or DB I/O. Unknown/unmapped restore stays blocked and
paused. No source/playback is opened by metadata restoration.

The pure Audio test definitions use literals, bounded JSON, MemoryStream and
fake-owner negatives. `AudioSourceAndStateOwnedTests` separately defines two
real legacy/managed rows using exclusive new workspace-cache leaves,
SID/Native private admission, selected SQLite/schema, synthetic owned source
bytes, SHA/metadata CAS, durable revision conflicts, paused fresh-host restore
with a no-play sentinel, mutation refusal and parent/use lifetime. Before/change
images and all successful/failed fixture trees are retained. All setup is in
test bodies; discovery and constructors perform none of those effects.
These definitions are not proof of source open, durable CAS, decoder/player,
D1 roundtrip or GUI behavior. Their real effects require Main's separate exact
scope and the single runtime owner's current-input binding. No source writer
ran them, and unrelated parser/probe/fake-UI passes do not cover them.
