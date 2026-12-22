using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Storage;

/// <summary>
/// Identifies a verified directory staging lease. This ID is independent of
/// the ingest transaction ID and is not publication authority by itself.
/// </summary>
public sealed record StagedComicSource(
    Guid StageOperationId,
    string FullPath,
    ComicSourceManifest ExpectedManifest)
{
    public Guid StageOperationId { get; } = StageOperationId != Guid.Empty
        ? StageOperationId
        : throw new ArgumentException(
            "A comic directory staging operation id is required.",
            nameof(StageOperationId));

    public string FullPath { get; } = Path.IsPathFullyQualified(FullPath)
        ? Path.GetFullPath(FullPath)
        : throw new ArgumentException(
            "A fully-qualified staged comic path is required.",
            nameof(FullPath));

    public ComicSourceManifest ExpectedManifest { get; } =
        ExpectedManifest ?? throw new ArgumentNullException(
            nameof(ExpectedManifest));

}

public interface IComicSourceStagingCapability
{
    /// <summary>
    /// The live staging root semantics. Existing implementations that predate
    /// library-incoming remain temporary-work capabilities.
    /// </summary>
    ComicSourceStagingKind StagingKind =>
        ComicSourceStagingKind.TemporaryWork;

    /// <summary>The active capability's stable staging facts, never a replacement DTO.</summary>
    StagedComicSource Staged { get; }

    /// <summary>
    /// Invokes publication while the implementation retains its live operation
    /// use/session epoch, payload guard and owner lock. The callback proof is an
    /// observed relation, not a substitute for that live capability.
    /// </summary>
    Task<TResult> RunVerifiedPublishAsync<TResult>(
        Guid ingestOperationId,
        Func<ComicSourcePublishProof, CancellationToken, Task<TResult>>
            publish,
        CancellationToken cancellationToken);
}

public enum ComicSourceStagingKind
{
    TemporaryWork,
    LibraryIncoming
}

/// <summary>
/// Immutable facts observed after the genuine staging operation and payload
/// directory identities exist, but before the first file copy. This is crash
/// evidence, not a staging capability or publication grant.
/// </summary>
public sealed record ComicSourcePreCopyRegistration(
    Guid StageOperationId,
    ComicSourceStagingKind StagingKind,
    string StageRootPath,
    RootIdentity StageRootIdentity,
    string PayloadPath,
    RootIdentity PayloadIdentity,
    ComicSourceManifest Manifest,
    Guid? IngestOperationId = null)
{
    public Guid StageOperationId { get; } =
        StageOperationId != Guid.Empty
            ? StageOperationId
            : throw new ArgumentException(
                "A comic source staging operation id is required.",
                nameof(StageOperationId));

    public ComicSourceStagingKind StagingKind { get; } =
        Enum.IsDefined(StagingKind)
            ? StagingKind
            : throw new ArgumentException(
                "A comic source staging kind is required.",
                nameof(StagingKind));

    public string StageRootPath { get; } =
        Path.IsPathFullyQualified(StageRootPath)
            ? Path.GetFullPath(StageRootPath)
            : throw new ArgumentException(
                "A fully-qualified staging root path is required.",
                nameof(StageRootPath));

    public string PayloadPath { get; } =
        Path.IsPathFullyQualified(PayloadPath)
            ? Path.GetFullPath(PayloadPath)
            : throw new ArgumentException(
                "A fully-qualified staging payload path is required.",
                nameof(PayloadPath));

    public RootIdentity StageRootIdentity { get; } =
        StageRootIdentity ?? throw new ArgumentNullException(
            nameof(StageRootIdentity));

    public RootIdentity PayloadIdentity { get; } =
        PayloadIdentity ?? throw new ArgumentNullException(
            nameof(PayloadIdentity));

    public ComicSourceManifest Manifest { get; } =
        Manifest is
        {
            Kind: ComicSourceKind.ImageDirectory,
            DirectoryFiles: not null,
            Directories: not null
        }
            ? Manifest
            : throw new ArgumentException(
                "A complete image-directory manifest is required.",
                nameof(Manifest));

    public Guid? IngestOperationId { get; } =
        IngestOperationId is null
            ? null
            : IngestOperationId != Guid.Empty
                ? IngestOperationId
                : throw new ArgumentException(
                    "A nonempty ingest operation id is required when supplied.",
                    nameof(IngestOperationId));
}

/// <summary>
/// Callback evidence produced only for the active staging capability. The
/// staging and ingest IDs have separate semantics and are not expected to be
/// equal. Root identities bind the proof to the current operation root and the
/// payload originally created by that staging lease.
/// </summary>
public sealed record ComicSourcePublishProof(
    StagedComicSource Staged,
    Guid IngestOperationId,
    RootIdentity WorkRootIdentity,
    RootIdentity PayloadIdentity,
    ComicSourceStagingKind StagingKind =
        ComicSourceStagingKind.TemporaryWork)
{
    public StagedComicSource Staged { get; } =
        Staged ?? throw new ArgumentNullException(nameof(Staged));

    public Guid IngestOperationId { get; } =
        IngestOperationId != Guid.Empty
            ? IngestOperationId
            : throw new ArgumentException(
                "A comic source ingest operation id is required.",
                nameof(IngestOperationId));

    public RootIdentity WorkRootIdentity { get; } =
        WorkRootIdentity ?? throw new ArgumentNullException(
            nameof(WorkRootIdentity));

    public RootIdentity PayloadIdentity { get; } =
        PayloadIdentity ?? throw new ArgumentNullException(
            nameof(PayloadIdentity));
}

public sealed record CommittedComicSource(
    Guid StageOperationId,
    string FullPath,
    string RelativePath,
    ComicSourceManifest ExpectedManifest)
{
    public Guid StageOperationId { get; } =
        StageOperationId != Guid.Empty
            ? StageOperationId
            : throw new ArgumentException(
                "A committed comic directory staging operation id is required.",
                nameof(StageOperationId));

    public string FullPath { get; } = Path.IsPathFullyQualified(FullPath)
        ? Path.GetFullPath(FullPath)
        : throw new ArgumentException(
            "A fully-qualified committed comic path is required.",
            nameof(FullPath));

    public string RelativePath { get; } = !string.IsNullOrWhiteSpace(
            RelativePath)
        && !Path.IsPathRooted(RelativePath)
        && StringComparer.Ordinal.Equals(
            Path.GetFileName(RelativePath),
            RelativePath)
            ? RelativePath
            : throw new ArgumentException(
                "A direct relative comic path is required.",
                nameof(RelativePath));

    public ComicSourceManifest ExpectedManifest { get; } =
        ExpectedManifest ?? throw new ArgumentNullException(
            nameof(ExpectedManifest));

    public ComicSourceKind Kind => ExpectedManifest.Kind;

    public CommittedFile AsCommittedFile() =>
        new(
            FullPath,
            RelativePath,
            ExpectedManifest.SourceLength,
            ExpectedManifest.SourceSha256);
}

public interface IComicSourceStorage
{
    Task<CommittedComicSource> PublishDirectoryAsync(
        Guid operationId,
        LibraryFolders folders,
        IComicSourceStagingCapability staged,
        string targetFilename,
        CancellationToken cancellationToken);
}
