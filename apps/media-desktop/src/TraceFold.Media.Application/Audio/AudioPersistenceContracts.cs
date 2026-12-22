using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Audio;

/// <summary>Stable persisted identity only. It cannot restore an epoch, lease or source-access grant.</summary>
public sealed record AudioPersistentSpaceKey
{
    public AudioPersistentSpaceKey(WriterOwnerKind kind, Guid? managedSpaceId, RootIdentity dataRootIdentity,
        string databasePath, string libraryRoot)
    {
        ArgumentNullException.ThrowIfNull(dataRootIdentity);
        if (kind is not (WriterOwnerKind.Legacy or WriterOwnerKind.Managed)
            || kind == WriterOwnerKind.Managed && (managedSpaceId is null || managedSpaceId == Guid.Empty)
            || kind == WriterOwnerKind.Legacy && managedSpaceId is not null
            || !Path.IsPathFullyQualified(databasePath) || !Path.IsPathFullyQualified(libraryRoot))
            throw new AudioException(AudioErrorCode.ContextMismatch);
        Kind = kind; ManagedSpaceId = managedSpaceId; DataRootIdentity = dataRootIdentity;
        DatabasePath = Path.GetFullPath(databasePath);
        LibraryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
    }
    public WriterOwnerKind Kind { get; }
    public Guid? ManagedSpaceId { get; }
    public RootIdentity DataRootIdentity { get; }
    public string DatabasePath { get; }
    public string LibraryRoot { get; }
    public static AudioPersistentSpaceKey FromBinding(AudioSpaceBinding binding) => new(binding.Session.Kind,
        binding.ManagedSpaceId?.Value, binding.DataRootIdentity, binding.DatabasePath, binding.LibraryRoot);
    public bool Matches(AudioSpaceBinding binding) => Kind == binding.Session.Kind
        && ManagedSpaceId == binding.ManagedSpaceId?.Value && DataRootIdentity == binding.DataRootIdentity
        && StringComparer.OrdinalIgnoreCase.Equals(DatabasePath, binding.DatabasePath)
        && StringComparer.OrdinalIgnoreCase.Equals(LibraryRoot, binding.LibraryRoot);
}

public enum AudioRepeatMode { Off, One, All }
public enum AudioPersistenceStatus { Unavailable, NotLoaded, Clean, Dirty, Conflict, Failed }
public enum AudioStateSaveStatus { Saved, VersionConflict }

/// <summary>Schema-tagged metadata. Queue entries are the sole playlist; PlaybackOrder is their permutation.</summary>
public sealed record AudioPersistentSnapshot(int SchemaVersion, AudioPersistentSpaceKey Space,
    IReadOnlyList<AudioQueueEntry> Entries, Guid? CurrentEntryId,
    IReadOnlyDictionary<Guid, AudioSavedProgress> Progress, AudioRepeatMode RepeatMode,
    bool Shuffle, IReadOnlyList<Guid> PlaybackOrder, IReadOnlyDictionary<Guid, string>? BlockedEntries = null)
{
    public const int CurrentSchemaVersion = 2;
    public static bool SupportsSchema(int version) => version is 1 or CurrentSchemaVersion;
}
public sealed record AudioStoredSession(long Revision, AudioPersistentSnapshot Snapshot);
public sealed record AudioStateSaveResult(AudioStateSaveStatus Status, long Revision);

/// <summary>
/// Infrastructure mints this from the real selected/admitted host. Binding is
/// immutable and revalidated before DB I/O; a snapshot key/path is never a grant.
/// Missing state has expected revision 0; saved revisions are positive, monotonic.
/// Failed/unknown commits throw without inventing a new successful revision.
/// </summary>
public interface IAudioQueueProgressStore
{
    AudioSpaceBinding Binding { get; }
    Task<AudioStoredSession?> LoadAsync(CancellationToken cancellationToken);
    Task<AudioStateSaveResult> SaveAsync(long expectedRevision, AudioPersistentSnapshot snapshot,
        CancellationToken cancellationToken);
}
public interface IAudioQueueProgressStoreFactory
{
    Task<IAudioQueueProgressStore> CreateAsync(CancellationToken cancellationToken);
}
