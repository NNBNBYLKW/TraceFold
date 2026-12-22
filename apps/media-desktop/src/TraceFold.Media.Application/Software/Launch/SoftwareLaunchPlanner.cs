using System.Text;

namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Pure launch planning. It validates persisted observations and produces only
/// Software-root-relative data; it does not resolve roots or start a process.
/// </summary>
public static class SoftwareLaunchPlanner
{
    public static SoftwareLaunchPlan Create(
        SoftwareLaunchCatalogSnapshot? snapshot,
        SoftwareLaunchPlanRequest request,
        SoftwareLaunchLimits? limits = null)
    {
        SoftwareLaunchLimits effective = (limits ?? new()) with { };
        effective.Validate();
        if (request is null)
            throw Error(SoftwareLaunchErrorCode.InvalidRequest);
        ValidateRequest(request);
        if (snapshot is null)
            throw Error(SoftwareLaunchErrorCode.NotFound);
        RequireSnapshot(snapshot, request);
        ValidatePayloadPath(snapshot.RelativePayloadPath,
            snapshot.PublicationId, effective);
        if (!IsSha256(snapshot.PayloadSha256)
            || !IsSha256(snapshot.IntentFingerprint)
            || snapshot.PayloadVersion < 1)
            throw Error(SoftwareLaunchErrorCode.InvalidManifest);

        Dictionary<string, SoftwareLaunchManifestEntry> manifestByPath =
            ValidateManifest(snapshot.Manifest, effective);
        SoftwareTargetPayloadEntry[] targetEntries = snapshot.Manifest
            .Select(item => new SoftwareTargetPayloadEntry(item.RelativePath,
                item.Kind, item.Length, item.Sha256?.ToUpperInvariant()))
            .ToArray();
        if (!StringComparer.Ordinal.Equals(
                SoftwareTargetPayloadPlanner.ComputePayloadSha256(targetEntries),
                snapshot.PayloadSha256))
            throw Error(SoftwareLaunchErrorCode.InvalidManifest);
        if (snapshot.LaunchEntries.Count == 0)
            throw Error(SoftwareLaunchErrorCode.NoLaunchConfig);
        if (snapshot.LaunchEntries.Any(item => item is null))
            throw Error(SoftwareLaunchErrorCode.InvalidManifest);
        if (snapshot.LaunchEntries.Count > effective.MaximumLaunchEntries)
            throw Error(SoftwareLaunchErrorCode.BudgetExceeded);
        for (int index = 0; index < snapshot.LaunchEntries.Count; index++)
            if (snapshot.LaunchEntries[index].Ordinal != index)
                throw Error(SoftwareLaunchErrorCode.InvalidManifest);

        SoftwareLaunchCatalogEntry? selected = snapshot.LaunchEntries
            .SingleOrDefault(item => item.Ordinal == request.LaunchOrdinal);
        if (selected is null)
            throw Error(SoftwareLaunchErrorCode.LaunchOrdinalOutOfRange);
        if (selected.RelativeFile is null
            || selected.RelativeWorkingDirectory is null)
            throw Error(SoftwareLaunchErrorCode.InvalidRequest);
        if (!manifestByPath.TryGetValue(selected.RelativeFile,
                out SoftwareLaunchManifestEntry? executable))
            throw Error(SoftwareLaunchErrorCode.EntryNotFound);
        if (executable.Kind != SoftwareEntryKind.File)
            throw Error(SoftwareLaunchErrorCode.EntryNotExecutable);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetExtension(executable.RelativePath), ".exe"))
            throw Error(SoftwareLaunchErrorCode.Unsupported);
        if (selected.RelativeWorkingDirectory.Length != 0)
        {
            SoftwareLaunchManifestEntry? workDirectory = snapshot.Manifest
                .SingleOrDefault(item => StringComparer.Ordinal.Equals(
                    item.RelativePath, selected.RelativeWorkingDirectory));
            if (workDirectory is null || workDirectory.Kind
                != SoftwareEntryKind.Directory)
                throw Error(SoftwareLaunchErrorCode.InvalidWorkingDirectory);
        }

        if (executable.Sha256 is null)
            throw Error(SoftwareLaunchErrorCode.InvalidManifest);
        string[] arguments = ValidateArguments(selected.Arguments, effective);
        string executablePath = CombineRelative(
            snapshot.RelativePayloadPath, executable.RelativePath);
        string workingDirectoryPath = selected.RelativeWorkingDirectory.Length == 0
            ? snapshot.RelativePayloadPath
            : CombineRelative(snapshot.RelativePayloadPath,
                selected.RelativeWorkingDirectory);
        return new(snapshot.PackageId, snapshot.MediaAssetId,
            snapshot.MetadataVersion, snapshot.LifecycleVersion,
            snapshot.ImportOperationId, snapshot.PublicationId,
            snapshot.IntentFingerprint, snapshot.RelativePayloadPath,
            snapshot.PayloadSha256, snapshot.PayloadVersion,
            selected.Ordinal, executablePath, executable.Length,
            executable.Sha256.ToUpperInvariant(), arguments,
            workingDirectoryPath, snapshot.Manifest);
    }

    private static void RequireSnapshot(
        SoftwareLaunchCatalogSnapshot snapshot, SoftwareLaunchPlanRequest request)
    {
        if (snapshot.PackageId == Guid.Empty || snapshot.MediaAssetId == Guid.Empty
            || snapshot.ImportOperationId == Guid.Empty
            || snapshot.PublicationId == Guid.Empty)
            throw Error(SoftwareLaunchErrorCode.InvalidRequest);
        if (request.PackageId != snapshot.PackageId
            || request.MediaAssetId != snapshot.MediaAssetId
            || snapshot.PackageId != snapshot.MediaAssetId)
            throw Error(SoftwareLaunchErrorCode.IdentityMismatch);
        if (!snapshot.IsActive)
            throw Error(SoftwareLaunchErrorCode.Inactive);
        if (request.ExpectedMetadataVersion != snapshot.MetadataVersion)
            throw Error(SoftwareLaunchErrorCode.StaleMetadata);
        if (request.ExpectedLifecycleVersion != snapshot.LifecycleVersion)
            throw Error(SoftwareLaunchErrorCode.StaleLifecycle);
    }

    private static void ValidateRequest(SoftwareLaunchPlanRequest request)
    {
        if (request.PackageId == Guid.Empty || request.MediaAssetId == Guid.Empty
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0)
            throw Error(SoftwareLaunchErrorCode.InvalidRequest);
        if (request.PackageId != request.MediaAssetId)
            throw Error(SoftwareLaunchErrorCode.IdentityMismatch);
    }

    private static Dictionary<string, SoftwareLaunchManifestEntry> ValidateManifest(
        IReadOnlyList<SoftwareLaunchManifestEntry> manifest,
        SoftwareLaunchLimits limits)
    {
        if (manifest.Any(item => item is null))
            throw Error(SoftwareLaunchErrorCode.InvalidManifest);
        if (manifest.Count > limits.MaximumManifestEntries
            || manifest.Count(item => item.Kind == SoftwareEntryKind.Directory)
                > limits.MaximumDirectories)
            throw Error(SoftwareLaunchErrorCode.BudgetExceeded);
        var entriesByPath = new Dictionary<string, SoftwareLaunchManifestEntry>(
            StringComparer.Ordinal);
        var fileKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        var collisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? previous = null;
        for (int index = 0; index < manifest.Count; index++)
        {
            SoftwareLaunchManifestEntry entry = manifest[index];
            if (entry is null || entry.RawOrdinal != index
                || entry.RelativePath is null
                || (previous is not null && StringComparer.Ordinal.Compare(
                    previous, entry.RelativePath) >= 0))
                throw Error(SoftwareLaunchErrorCode.InvalidManifest);
            SoftwarePackageEntry validated;
            try
            {
                validated = new SoftwarePackageEntry(entry.RelativePath,
                    entry.Kind, entry.Length, entry.Sha256);
            }
            catch (Exception error)
            {
                throw Error(SoftwareLaunchErrorCode.InvalidManifest, error);
            }
            if (validated.RelativePath != entry.RelativePath
                || !IsSafeRelativePath(entry.RelativePath)
                || Encoding.UTF8.GetByteCount(entry.RelativePath)
                    > limits.MaximumRelativePathBytes
                || entry.RelativePath.Count(character => character == '/') + 1
                    > limits.MaximumDepth
                || entry.RelativePath.Split('/').Any(part =>
                    Encoding.UTF8.GetByteCount(part)
                        > limits.MaximumMemberNameBytes)
                || !collisions.Add(
                    entry.RelativePath.Normalize(NormalizationForm.FormC)))
                throw Error(SoftwareLaunchErrorCode.InvalidManifest);
            if (entry.Kind == SoftwareEntryKind.File)
            {
                fileKeys.Add(entry.RelativePath.Normalize(
                    NormalizationForm.FormC));
            }
            else
                directories.Add(entry.RelativePath);
            entriesByPath.Add(entry.RelativePath, entry);
            previous = entry.RelativePath;
        }
        foreach (SoftwareLaunchManifestEntry entry in manifest)
        {
            string? parent = Parent(entry.RelativePath);
            while (parent is not null)
            {
                if (fileKeys.Contains(parent.Normalize(NormalizationForm.FormC)))
                    throw Error(SoftwareLaunchErrorCode.InvalidManifest);
                if (!directories.Contains(parent))
                    throw Error(SoftwareLaunchErrorCode.InvalidManifest);
                parent = Parent(parent);
            }
        }
        return entriesByPath;
    }

    private static string[] ValidateArguments(
        IReadOnlyList<string> arguments, SoftwareLaunchLimits limits)
    {
        if (arguments.Count > limits.MaximumArgumentsPerEntry)
            throw Error(SoftwareLaunchErrorCode.BudgetExceeded);
        var copy = new string[arguments.Count];
        int total = 0;
        for (int index = 0; index < arguments.Count; index++)
        {
            string argument = arguments[index];
            if (argument is null || argument.Contains('\0')
                || argument.Length > limits.MaximumArgumentCharacters)
                throw Error(SoftwareLaunchErrorCode.InvalidRequest);
            total = checked(total + argument.Length);
            if (total > limits.MaximumTotalArgumentCharacters)
                throw Error(SoftwareLaunchErrorCode.BudgetExceeded);
            copy[index] = argument;
        }
        return copy;
    }

    private static void ValidatePayloadPath(
        string path, Guid expectedPublicationId, SoftwareLaunchLimits limits)
    {
        try
        {
            _ = new SoftwarePackageEntry(path, SoftwareEntryKind.Directory, 0);
        }
        catch (Exception error)
        {
            throw Error(SoftwareLaunchErrorCode.InvalidManifest, error);
        }
        if (!IsSafeRelativePath(path))
            throw Error(SoftwareLaunchErrorCode.InvalidManifest);
        string[] segments = path.Split('/');
        if (Encoding.UTF8.GetByteCount(path) > limits.MaximumRelativePathBytes
            || segments.Length > limits.MaximumDepth)
            throw Error(SoftwareLaunchErrorCode.BudgetExceeded);
        const string prefix = ".tracefold-software-publication-";
        if (segments.Length != 2
            || !segments[0].StartsWith(prefix, StringComparison.Ordinal)
            || segments[0].Length != prefix.Length + 32
            || !Guid.TryParseExact(segments[0][prefix.Length..], "N",
                out Guid publicationId)
            || publicationId != expectedPublicationId
            || segments[1] != "payload")
            throw Error(SoftwareLaunchErrorCode.InvalidManifest);
    }

    private static string CombineRelative(string root, string child) =>
        root + "/" + child;

    private static bool IsSafeRelativePath(string path) =>
        path.Split('/').All(part => part.Length is > 0 and <= 255
            && !part.EndsWith('.') && !part.EndsWith(' ')
            && !part.Any(character => char.IsControl(character)
                || "<>:\"|?*".Contains(character))
            && !IsReservedDeviceName(part.Normalize(NormalizationForm.FormC)));

    private static bool IsReservedDeviceName(string value)
    {
        int dot = value.IndexOf('.');
        string stem = dot < 0 ? value : value[..dot];
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || stem.Length == 4
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && stem[3] is >= '1' and <= '9';
    }

    private static string? Parent(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? null : path[..slash];
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);

    private static SoftwareLaunchException Error(SoftwareLaunchErrorCode code,
        Exception? inner = null) => new(code, inner);
}
