using System.Text.Json.Serialization;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Ingest;

public static class ExplicitComicFolderImportIdentity
{
    public const string GroupingRule = "explicit-comic-folder-import";
}

/// <summary>
/// Durable crash evidence captured before payload creation. It is not a live
/// staging capability, source grant or publication authority.
/// </summary>
public sealed record ExplicitComicFolderImportIntent(
    string SourceCanonicalPath,
    RootIdentity SourceIdentity,
    string LibraryCanonicalPath,
    RootIdentity LibraryIdentity,
    string TargetFilename,
    string ReviewFingerprint,
    WriterOwnerKind SessionKind,
    Guid? LegacyOwnerInstanceId,
    Guid? ManagedSpaceId,
    Guid ProcessEpoch,
    Guid? LegacyLeaseId,
    Guid? ManagedClaimId,
    RootIdentity? ManagedDataRootIdentity,
    [property: JsonRequired] bool InitialDisplayUsesManifestOrder = false);

public sealed record ExplicitComicFolderPreview(
    string SourceDirectory,
    string SuggestedTargetFilename,
    ComicSourceManifest Manifest,
    string ReviewFingerprint,
    DateTimeOffset SourceLastWriteTimeUtc,
    bool TargetAvailable,
    bool InitialDisplayUsesManifestOrder = false)
{
    public int PageCount => Manifest.Pages.Count;

    public ComicSourceKind SourceKind => Manifest.Kind;

    public long SourceLength => Manifest.SourceLength;

    public string SourceSha256 => Manifest.SourceSha256;
}

public sealed record ExplicitComicFolderImportConfirmation(
    string ReviewFingerprint,
    string TargetFilename,
    bool ConfirmImport);

public enum ExplicitComicFolderImportOutcome
{
    Invalid,
    PreviewExpired,
    Conflict,
    NotReady,
    SourceChanged,
    ShuttingDown,
    Cancelled,
    Completed,
    CleanupPending,
    Failed
}

public sealed record ExplicitComicFolderImportResult(
    ExplicitComicFolderImportOutcome Outcome,
    string? ErrorCode,
    Guid? OperationId,
    Guid? AssetId,
    string TargetFilename)
{
    public bool Succeeded =>
        Outcome == ExplicitComicFolderImportOutcome.Completed;
}

public interface IExplicitComicFolderImportService
{
    InboxExclusiveWorkStatus CoordinationStatus { get; }

    Task<ExplicitComicFolderPreview> PreviewFolderAsync(
        string sourceDirectory,
        CancellationToken cancellationToken) =>
        PreviewFolderAsync(
            sourceDirectory,
            importPageOrder: null,
            cancellationToken: cancellationToken);

    Task<ExplicitComicFolderPreview> PreviewFolderAsync(
        string sourceDirectory,
        IReadOnlyList<string>? importPageOrder,
        CancellationToken cancellationToken);

    Task<ExplicitComicFolderImportResult> ImportPreviewAsync(
        ExplicitComicFolderPreview preview,
        ExplicitComicFolderImportConfirmation confirmation,
        CancellationToken cancellationToken);
}
