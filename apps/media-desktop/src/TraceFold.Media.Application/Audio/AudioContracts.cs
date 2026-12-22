using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Audio;

public static class AudioErrorCode
{
    public const string ContextMismatch = "audio.context_mismatch";
    public const string SourceChanged = "audio.source_changed";
    public const string SourceUnavailable = "audio.source_unavailable";
    public const string QueueInvalid = "audio.queue_invalid";
    public const string QueueFull = "audio.queue_full";
    public const string ProgressUnknown = "audio.progress_unknown";
    public const string PlaybackFailed = "audio.playback_failed";
    public const string ReleaseUnknown = "audio.release_unknown";
    public const string Closed = "audio.session_closed";
    public const string StateInvalid = "audio.state_invalid";
    public const string PersistenceUnavailable = "audio.persistence_unavailable";
    public const string PersistenceFailed = "audio.persistence_failed";
    public const string PersistenceConflict = "audio.persistence_conflict";
    public const string RestoreUnmapped = "audio.restore_unmapped";
    public const string RestoreSourceChanged = "audio.restore_source_changed";
}

public sealed class AudioException(string code, Exception? innerException = null) : IOException(code, innerException)
{
    public string Code { get; } = code;
}

/// <summary>Immutable identity/evidence only. It grants no path, DB or OS access.</summary>
public sealed class AudioSpaceBinding
{
    public AudioSpaceBinding(WriterSessionReference session, RootIdentity dataRootIdentity,
        string databasePath, string libraryRoot)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dataRootIdentity);
        if (session.Kind is not (WriterOwnerKind.Managed or WriterOwnerKind.Legacy)
            || !Path.IsPathFullyQualified(databasePath) || !Path.IsPathFullyQualified(libraryRoot))
            throw new AudioException(AudioErrorCode.ContextMismatch);
        Session = session; DataRootIdentity = dataRootIdentity;
        DatabasePath = Path.GetFullPath(databasePath);
        LibraryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
    }
    public WriterSessionReference Session { get; }
    public RootIdentity DataRootIdentity { get; }
    public string DatabasePath { get; }
    public string LibraryRoot { get; }
    public SpaceIdentityState IdentityState => Session.Kind == WriterOwnerKind.Managed
        ? SpaceIdentityState.Assigned : SpaceIdentityState.LegacyUnassigned;
    public SpaceId? ManagedSpaceId => Session.ManagedSpaceId;
    public bool SameSpace(AudioSpaceBinding other) => Session.Kind == other.Session.Kind
        && ManagedSpaceId == other.ManagedSpaceId && DataRootIdentity == other.DataRootIdentity
        && StringComparer.OrdinalIgnoreCase.Equals(DatabasePath, other.DatabasePath);
    public bool Matches(AudioSpaceBinding other) => SameSpace(other) && Session == other.Session
        && StringComparer.OrdinalIgnoreCase.Equals(LibraryRoot, other.LibraryRoot);
}

public sealed record AudioAssetReference
{
    public AudioAssetReference(Guid assetId, long expectedMetadataVersion)
    {
        if (assetId == Guid.Empty || expectedMetadataVersion < 0) throw new AudioException(AudioErrorCode.QueueInvalid);
        AssetId = assetId; ExpectedMetadataVersion = expectedMetadataVersion;
    }
    public Guid AssetId { get; }
    public long ExpectedMetadataVersion { get; }
}

/// <summary>Actual resolved row/content facts; metadata CAS is not a fabricated decoder/content version.</summary>
public sealed record AudioSourceVersion
{
    public AudioSourceVersion(Guid assetId, long metadataVersion, string sourceSha256, long sourceLength)
    {
        if (assetId == Guid.Empty || metadataVersion < 0 || sourceLength < 0
            || sourceSha256 is null || sourceSha256.Length != 64 || !sourceSha256.All(Uri.IsHexDigit))
            throw new AudioException(AudioErrorCode.SourceChanged);
        AssetId = assetId; MetadataVersion = metadataVersion;
        SourceSha256 = sourceSha256.ToUpperInvariant(); SourceLength = sourceLength;
    }
    public Guid AssetId { get; }
    public long MetadataVersion { get; }
    public string SourceSha256 { get; }
    public long SourceLength { get; }
}

public interface IAudioSourceAccessFactory
{
    Task<IAudioSourceAccess> CreateAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Infrastructure binds this to a real admitted selected host/DB/library and rechecks
/// its live owner and asset CAS before returning a lease. Callers supply no file path.
/// LegacyUnassigned uses the admitted legacy DB; it never requires an invented SpaceId.
/// </summary>
public interface IAudioSourceAccess
{
    AudioSpaceBinding Binding { get; }
    Task<IAudioSourceLease> OpenAsync(AudioAssetReference asset, CancellationToken cancellationToken);
}

/// <summary>
/// Optional queue-only recovery for a stale metadata CAS after the same asset's
/// content was already measured. Implementations must verify the current row
/// against the supplied content identity and reject all content/version regressions.
/// </summary>
public interface IAudioSourceAccessSameContentRebind
{
    Task<IAudioSourceLease> OpenSameContentAsync(
        AudioAssetReference staleAsset,
        AudioSourceVersion verifiedContent,
        CancellationToken cancellationToken);
}

/// <summary>
/// Owns a read-only seekable source and its genuine access use. Dispose confirms
/// closure or throws while retaining uncertain resources for explicit owner handling.
/// The playback adapter borrows Content and must stop before this lease is disposed.
/// </summary>
public interface IAudioSourceLease : IAsyncDisposable
{
    AudioSpaceBinding Binding { get; }
    AudioSourceVersion Version { get; }
    Stream Content { get; }
    string? ContentType { get; }
}

public enum AudioPlaybackState
{
    Unknown, Stopped, Paused, Buffering, Playing, Ended, CodecUnknown, Unsupported,
    Unavailable, Failed, ReleaseUnknown, Closed, Blocked
}

public enum AudioTransportCommand
{
    Play, Pause, Next, Previous, Seek
}

public enum AudioTransportCommandStatus
{
    Applied, NoChange, StaleTarget, Unavailable
}

/// <summary>
/// Result of a system transport request. Stale/no-target requests are benign and
/// never enter playback failure or resource-release handling.
/// </summary>
public sealed record AudioTransportCommandResult(
    AudioTransportCommandStatus Status,
    AudioSessionState State);

/// <summary>
/// Opaque request evidence captured synchronously on the system callback thread.
/// It binds one session issuer, admitted space, queue entry/asset, selection epoch
/// and playback generation. The ticket grants no source, store or adapter access.
/// </summary>
public sealed class AudioTransportTicket
{
    internal AudioTransportTicket(
        AudioPlaybackSession issuer,
        AudioSpaceBinding binding,
        AudioQueueEntry entry,
        long selectionEpoch,
        Guid playbackId)
    {
        Issuer = issuer;
        Binding = binding;
        Entry = entry;
        SelectionEpoch = selectionEpoch;
        PlaybackId = playbackId;
    }

    internal AudioPlaybackSession Issuer { get; }
    internal AudioSpaceBinding Binding { get; }
    internal AudioQueueEntry Entry { get; }
    internal long SelectionEpoch { get; }
    internal Guid PlaybackId { get; }
    public Guid EntryId => Entry.EntryId;
    public Guid AssetId => Entry.Asset.AssetId;
    public Guid RequestedPlaybackId => PlaybackId;

    public bool MatchesTarget(AudioTransportTicket other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ReferenceEquals(Issuer, other.Issuer)
            && ReferenceEquals(Binding, other.Binding)
            && Binding.Matches(other.Binding)
            && EntryId == other.EntryId
            && AssetId == other.AssetId
            && Entry.Asset.ExpectedMetadataVersion
                == other.Entry.Asset.ExpectedMetadataVersion
            && SelectionEpoch == other.SelectionEpoch
            && PlaybackId == other.PlaybackId;
    }
}

public sealed record AudioStateTransportPublication(
    AudioSessionState State,
    AudioTransportTicket? Ticket);

/// <summary>
/// One bridge admission. Seal can revoke only a command that has not yet
/// committed at the Application command gate; committed commands drain normally.
/// </summary>
public sealed class AudioTransportAdmission
{
    private int _state;

    public AudioTransportAdmission(AudioTransportTicket ticket)
    {
        Ticket = ticket
            ?? throw new ArgumentNullException(nameof(ticket));
    }

    internal AudioTransportTicket Ticket { get; }
    public bool IsRevoked => Volatile.Read(ref _state) == 2;

    public bool TryRevoke() =>
        Interlocked.CompareExchange(ref _state, 2, 0) == 0;

    internal bool TryCommit() =>
        Interlocked.CompareExchange(ref _state, 1, 0) == 0;

    internal bool Matches(AudioTransportTicket ticket) =>
        ReferenceEquals(Ticket, ticket);
}

public enum AudioPlaybackObservationKind
{
    Snapshot,
    PlaybackRateOnly
}

/// <summary>Measured adapter facts only. Null position/duration means Unknown.</summary>
public sealed record AudioPlaybackObservation(Guid PlaybackId, AudioPlaybackState State,
    TimeSpan? Position = null, TimeSpan? Duration = null, string? ErrorCode = null,
    double? PlaybackRate = null,
    AudioPlaybackObservationKind Kind =
        AudioPlaybackObservationKind.Snapshot);

public static class AudioPlaybackRateOptions
{
    public const double Default = 1.0;

    public static readonly IReadOnlyList<double> Supported =
        Array.AsReadOnly(new[] { 0.75, 1.0, 1.25, 1.5, 2.0 });

    public static bool IsSupported(double rate) =>
        double.IsFinite(rate)
        && Supported.Any(candidate =>
            Math.Abs(candidate - rate) <= 0.0001);
}

/// <summary>
/// The Windows adapter owns MediaPlayer/PlaybackList and apartment dispatch. No
/// WinRT or playback SDK is required by Application. Prepare never auto-plays and
/// reports Paused only after real preparation; unknown/unsupported codecs are explicit.
/// PlaybackId is echoed on every observation so late old-item callbacks can be ignored.
/// Stop completes only after the adapter no longer reads the borrowed source.
/// </summary>
public interface IAudioPlaybackAdapter : IAsyncDisposable
{
    event Action<AudioPlaybackObservation>? PlaybackChanged;
    Task<AudioPlaybackObservation> PrepareAsync(Guid playbackId, IAudioSourceLease source,
        TimeSpan? resumePosition, CancellationToken cancellationToken);
    Task<AudioPlaybackObservation> PlayAsync(Guid playbackId, CancellationToken cancellationToken);
    Task<AudioPlaybackObservation> PauseAsync(Guid playbackId, CancellationToken cancellationToken);
    Task<AudioPlaybackObservation> SeekAsync(Guid playbackId, TimeSpan position, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}

public readonly record struct AudioPlaybackSettings(double Volume, bool IsMuted);

/// <summary>
/// Optional application-player volume capability. The adapter owns the desired
/// setting and applies it to every runtime it creates before playback begins.
/// </summary>
public interface IAudioPlaybackVolumeAdapter
{
    Task<AudioPlaybackSettings> SetVolumeAsync(
        double volume,
        bool isMuted,
        CancellationToken cancellationToken);
}

public readonly record struct AudioPlaybackRateSettings(double Rate);

/// <summary>
/// Optional application-player playback-rate capability. The adapter applies
/// the retained session rate to every new runtime and only reports a measured
/// runtime value after readback.
/// </summary>
public interface IAudioPlaybackRateAdapter
{
    Task<AudioPlaybackRateSettings> SetPlaybackRateAsync(
        Guid playbackId,
        double rate,
        CancellationToken cancellationToken);
}

public sealed record AudioQueueEntry(Guid EntryId, AudioAssetReference Asset);
public sealed record AudioQueueAppendOutcome(
    int AddedCount,
    int DuplicateCount,
    bool QueueWasEmpty,
    long QueueRevision);
public enum AudioQueueInsertionOutcome
{
    NoChange,
    Inserted,
    Moved,
    Unavailable,
    Ambiguous
}
public enum AudioQueueBoundary
{
    Start,
    End
}
public enum AudioQueueBoundaryMoveStatus
{
    Moved,
    NoChange,
    NotFound,
    Stale
}
public sealed record AudioQueueBoundaryMoveResult(
    AudioQueueBoundaryMoveStatus Status,
    Guid EntryId,
    AudioQueueBoundary Boundary,
    int? OriginalIndex,
    int? ResultIndex,
    long QueueRevisionAfterMove);
public enum AudioQueueEntrySelectionStatus
{
    Selected,
    AlreadyCurrent,
    Stale,
    NotFound,
    Closed
}
public sealed record AudioQueueEntrySelectionResult(
    AudioQueueEntrySelectionStatus Status,
    Guid EntryId,
    long QueueRevision);
public enum AudioQueueEntryRemovalStatus
{
    Removed,
    NotFound,
    Stale
}
public sealed record AudioQueueEntryRemoval
{
    internal AudioQueueEntryRemoval(
        AudioQueueEntry entry,
        int originalIndex,
        bool wasCurrent,
        Guid? currentEntryIdAfterRemoval,
        bool wasQueueEmptyAfterRemoval,
        int playbackOrderIndexBeforeRemoval,
        Guid? previousPlaybackEntryId,
        Guid? nextPlaybackEntryId,
        string? blockedReason,
        long queueRevisionAfterRemoval)
    {
        Entry = entry;
        OriginalIndex = originalIndex;
        WasCurrent = wasCurrent;
        CurrentEntryIdAfterRemoval =
            currentEntryIdAfterRemoval;
        WasQueueEmptyAfterRemoval =
            wasQueueEmptyAfterRemoval;
        PlaybackOrderIndexBeforeRemoval =
            playbackOrderIndexBeforeRemoval;
        PreviousPlaybackEntryId =
            previousPlaybackEntryId;
        NextPlaybackEntryId =
            nextPlaybackEntryId;
        BlockedReason = blockedReason;
        QueueRevisionAfterRemoval =
            queueRevisionAfterRemoval;
    }

    public AudioQueueEntry Entry { get; }
    public int OriginalIndex { get; }
    public bool WasCurrent { get; }
    public Guid? CurrentEntryIdAfterRemoval { get; }
    public bool WasQueueEmptyAfterRemoval { get; }
    public int PlaybackOrderIndexBeforeRemoval { get; }
    public Guid? PreviousPlaybackEntryId { get; }
    public Guid? NextPlaybackEntryId { get; }
    public string? BlockedReason { get; }
    public long QueueRevisionAfterRemoval { get; }
}
public sealed record AudioQueueEntryRemovalResult(
    AudioQueueEntryRemovalStatus Status,
    AudioQueueEntryRemoval? Removal);
public sealed record AudioSavedProgress(AudioSourceVersion Source, TimeSpan Position, TimeSpan? Duration, bool Completed);
public sealed record AudioQueueSnapshot(AudioSpaceBinding Space, IReadOnlyList<AudioQueueEntry> Entries,
    Guid? CurrentEntryId, IReadOnlyDictionary<Guid, AudioSavedProgress> Progress,
    AudioRepeatMode RepeatMode = AudioRepeatMode.Off, bool Shuffle = false, IReadOnlyList<Guid>? PlaybackOrder = null,
    IReadOnlyDictionary<Guid, string>? BlockedEntries = null);
public sealed record AudioSessionState(AudioQueueSnapshot Queue, AudioPlaybackState State,
    TimeSpan? Position, TimeSpan? Duration, AudioSourceVersion? Source, string? ErrorCode, bool IsClosing, bool IsClosed,
    AudioPersistenceStatus Persistence = AudioPersistenceStatus.Unavailable, long StoredRevision = 0,
    long QueueRevision = 0, double Volume = 1.0, bool IsMuted = false,
    double? PlaybackRate = AudioPlaybackRateOptions.Default);
