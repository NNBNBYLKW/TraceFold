using System.Collections.ObjectModel;
using System.Text;

namespace TraceFold.Media.Application.Software.Launch;

public enum SoftwareLaunchErrorCode
{
    InvalidRequest,
    NotFound,
    IdentityMismatch,
    StaleMetadata,
    StaleLifecycle,
    Inactive,
    NoLaunchConfig,
    LaunchOrdinalOutOfRange,
    EntryNotFound,
    EntryNotExecutable,
    Unsupported,
    InvalidManifest,
    InvalidWorkingDirectory,
    BudgetExceeded
}

public sealed class SoftwareLaunchException : InvalidOperationException
{
    public SoftwareLaunchException(SoftwareLaunchErrorCode code,
        Exception? innerException = null)
        : base(code.ToString(), innerException) => Code = code;

    public SoftwareLaunchErrorCode Code { get; }
}

public sealed record SoftwareLaunchLimits
{
    public int MaximumManifestEntries { get; init; } = 65534;
    public int MaximumDirectories { get; init; } = 16384;
    public int MaximumLaunchEntries { get; init; } = 32;
    public int MaximumArgumentsPerEntry { get; init; } = 32;
    public int MaximumArgumentCharacters { get; init; } = 2048;
    public int MaximumTotalArgumentCharacters { get; init; } = 8192;
    public int MaximumMemberNameBytes { get; init; } = 4096;
    public int MaximumRelativePathBytes { get; init; } = 32767;
    public int MaximumDepth { get; init; } = 128;

    public void Validate()
    {
        if (MaximumManifestEntries is < 1 or > 65534
            || MaximumDirectories is < 0 or > 65534
            || MaximumLaunchEntries is < 1 or > 128
            || MaximumArgumentsPerEntry is < 0 or > 128
            || MaximumArgumentCharacters is < 1 or > 32768
            || MaximumTotalArgumentCharacters < MaximumArgumentCharacters
            || MaximumMemberNameBytes is < 1 or > 65535
            || MaximumRelativePathBytes is < 1 or > 32767
            || MaximumDepth is < 1 or > 128)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.InvalidRequest);
    }
}

public sealed record SoftwareLaunchManifestEntry(
    int RawOrdinal,
    string RelativePath,
    SoftwareEntryKind Kind,
    long Length,
    string? Sha256);

public sealed class SoftwareLaunchCatalogEntry
{
    private const int MaximumArguments = 128;

    public SoftwareLaunchCatalogEntry(int ordinal, string relativeFile,
        IEnumerable<string> arguments, string relativeWorkingDirectory)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        Ordinal = ordinal;
        RelativeFile = relativeFile;
        string[] copy = arguments.Take(MaximumArguments + 1).ToArray();
        if (copy.Length > MaximumArguments)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.BudgetExceeded);
        Arguments = Array.AsReadOnly(copy);
        RelativeWorkingDirectory = relativeWorkingDirectory;
    }

    public int Ordinal { get; }
    public string RelativeFile { get; }
    public ReadOnlyCollection<string> Arguments { get; }
    public string RelativeWorkingDirectory { get; }
}

/// <summary>
/// Complete current catalog observation. This is data, not a filesystem,
/// process or root capability.
/// </summary>
public sealed class SoftwareLaunchCatalogSnapshot
{
    private const int MaximumManifestEntries = 65534;
    private const int MaximumLaunchEntries = 128;

    public SoftwareLaunchCatalogSnapshot(
        Guid packageId,
        Guid mediaAssetId,
        bool isActive,
        long metadataVersion,
        long lifecycleVersion,
        Guid importOperationId,
        Guid publicationId,
        string intentFingerprint,
        string relativePayloadPath,
        string payloadSha256,
        int payloadVersion,
        IEnumerable<SoftwareLaunchManifestEntry> manifestEntries,
        IEnumerable<SoftwareLaunchCatalogEntry> launchEntries)
    {
        ArgumentNullException.ThrowIfNull(intentFingerprint);
        ArgumentNullException.ThrowIfNull(relativePayloadPath);
        ArgumentNullException.ThrowIfNull(payloadSha256);
        ArgumentNullException.ThrowIfNull(manifestEntries);
        ArgumentNullException.ThrowIfNull(launchEntries);
        PackageId = packageId;
        MediaAssetId = mediaAssetId;
        IsActive = isActive;
        MetadataVersion = metadataVersion;
        LifecycleVersion = lifecycleVersion;
        ImportOperationId = importOperationId;
        PublicationId = publicationId;
        IntentFingerprint = intentFingerprint;
        RelativePayloadPath = relativePayloadPath;
        PayloadSha256 = payloadSha256;
        PayloadVersion = payloadVersion;
        SoftwareLaunchManifestEntry[] manifestCopy = manifestEntries
            .Take(MaximumManifestEntries + 1).ToArray();
        if (manifestCopy.Length > MaximumManifestEntries)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.BudgetExceeded);
        SoftwareLaunchCatalogEntry[] launchCopy = launchEntries
            .Take(MaximumLaunchEntries + 1).ToArray();
        if (launchCopy.Length > MaximumLaunchEntries)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.BudgetExceeded);
        Manifest = Array.AsReadOnly(manifestCopy);
        LaunchEntries = Array.AsReadOnly(launchCopy);
    }

    public Guid PackageId { get; }
    public Guid MediaAssetId { get; }
    public bool IsActive { get; }
    public long MetadataVersion { get; }
    public long LifecycleVersion { get; }
    public Guid ImportOperationId { get; }
    public Guid PublicationId { get; }
    public string IntentFingerprint { get; }
    public string RelativePayloadPath { get; }
    public string PayloadSha256 { get; }
    public int PayloadVersion { get; }
    public ReadOnlyCollection<SoftwareLaunchManifestEntry> Manifest { get; }
    public ReadOnlyCollection<SoftwareLaunchCatalogEntry> LaunchEntries { get; }
}

public sealed record SoftwareLaunchPlanRequest(
    Guid PackageId,
    Guid MediaAssetId,
    long ExpectedMetadataVersion,
    long ExpectedLifecycleVersion,
    int LaunchOrdinal);

public sealed class SoftwareLaunchPlan
{
    private const int MaximumManifestEntries = 65534;
    private const int MaximumArguments = 128;

    internal SoftwareLaunchPlan(Guid packageId, Guid mediaAssetId,
        long metadataVersion, long lifecycleVersion, Guid importOperationId,
        Guid publicationId, string intentFingerprint, string relativePayloadPath,
        string payloadSha256, int payloadVersion, int launchOrdinal,
        string relativeExecutablePath, long executableLength,
        string executableSha256, IEnumerable<string> arguments,
        string relativeWorkingDirectoryPath,
        IEnumerable<SoftwareLaunchManifestEntry> manifest)
    {
        PackageId = packageId;
        MediaAssetId = mediaAssetId;
        MetadataVersion = metadataVersion;
        LifecycleVersion = lifecycleVersion;
        ImportOperationId = importOperationId;
        PublicationId = publicationId;
        IntentFingerprint = intentFingerprint;
        RelativePayloadPath = relativePayloadPath;
        PayloadSha256 = payloadSha256;
        PayloadVersion = payloadVersion;
        LaunchOrdinal = launchOrdinal;
        RelativeExecutablePath = relativeExecutablePath;
        ExecutableLength = executableLength;
        ExecutableSha256 = executableSha256;
        string[] argumentCopy = arguments.Take(MaximumArguments + 1).ToArray();
        if (argumentCopy.Length > MaximumArguments)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.BudgetExceeded);
        Arguments = Array.AsReadOnly(argumentCopy);
        RelativeWorkingDirectoryPath = relativeWorkingDirectoryPath;
        SoftwareLaunchManifestEntry[] manifestCopy = manifest
            .Take(MaximumManifestEntries + 1).ToArray();
        if (manifestCopy.Length > MaximumManifestEntries)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.BudgetExceeded);
        Manifest = Array.AsReadOnly(manifestCopy);
    }

    public Guid PackageId { get; }
    public Guid MediaAssetId { get; }
    public long MetadataVersion { get; }
    public long LifecycleVersion { get; }
    public Guid ImportOperationId { get; }
    public Guid PublicationId { get; }
    public string IntentFingerprint { get; }
    public string RelativePayloadPath { get; }
    public string PayloadSha256 { get; }
    public int PayloadVersion { get; }
    public int LaunchOrdinal { get; }
    public string RelativeExecutablePath { get; }
    public long ExecutableLength { get; }
    public string ExecutableSha256 { get; }
    public ReadOnlyCollection<string> Arguments { get; }
    public string RelativeWorkingDirectoryPath { get; }
    public ReadOnlyCollection<SoftwareLaunchManifestEntry> Manifest { get; }
}

/// <summary>Read-only catalog projection; it does not acquire filesystem or root access.</summary>
public interface ISoftwareLaunchCatalogReader
{
    ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
        Guid packageId,
        Guid mediaAssetId,
        CancellationToken cancellationToken);
}
