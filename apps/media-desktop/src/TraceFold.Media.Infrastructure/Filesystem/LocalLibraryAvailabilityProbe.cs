using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Filesystem;

public sealed class LocalLibraryAvailabilityProbe : ILibraryAvailabilityProbe
{
    private static readonly EnumerationOptions RecursiveOwnedEnumeration = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = 0
    };

    private readonly Func<string, IEnumerable<LibraryAvailabilityMetadataEntry>> enumerate;
    private readonly IDbContextFactory<MediaDesktopDbContext>? contexts;

    public LocalLibraryAvailabilityProbe()
        : this(LibraryAvailabilityMetadataBatch.Enumerate, null) { }

    public LocalLibraryAvailabilityProbe(
        IDbContextFactory<MediaDesktopDbContext> contextFactory)
        : this(
            LibraryAvailabilityMetadataBatch.Enumerate,
            contextFactory
                ?? throw new ArgumentNullException(
                    nameof(contextFactory))) { }

    // Instance-local enumeration seam for deterministic failure/cancellation tests; no shared filesystem cache.
    internal LocalLibraryAvailabilityProbe(
        Func<string, IEnumerable<LibraryAvailabilityMetadataEntry>> enumerate,
        IDbContextFactory<MediaDesktopDbContext>? contextFactory = null)
    {
        this.enumerate = enumerate ?? throw new ArgumentNullException(nameof(enumerate));
        contexts = contextFactory;
    }

    public async ValueTask<IReadOnlyList<LibraryAssetAvailability>>
        ProbeStorageRootAsync(
            string rootDirectory,
            LibraryStorageRoot root,
            IReadOnlyList<LibraryAvailabilityEntry> entries,
            CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(entries);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(root)
            || entries.Any(entry =>
                entry is null
                || entry.StorageRoot != root
                || !Enum.IsDefined(entry.Kind)))
        {
            return Repeat(
                entries.Count,
                LibraryAssetAvailability.InvalidPath);
        }
        if (root == LibraryStorageRoot.Library)
        {
            return entries.All(entry =>
                entry.Kind is LibraryAssetEntryKind.File
                    or LibraryAssetEntryKind.ImageDirectory)
                ? await ProbeAsync(
                    rootDirectory,
                    entries,
                    cancellationToken)
                : Repeat(
                    entries.Count,
                    LibraryAssetAvailability.InvalidPath);
        }
        if (entries.Any(entry =>
                entry.Kind != LibraryAssetEntryKind.SoftwarePackage
                || entry.AssetId is null
                || entry.AssetId == Guid.Empty))
        {
            return Repeat(
                entries.Count,
                LibraryAssetAvailability.InvalidPath);
        }
        if (contexts is null)
        {
            return Repeat(
                entries.Count,
                LibraryAssetAvailability.Unknown);
        }

        string softwareRoot;
        try
        {
            if (!Path.IsPathFullyQualified(rootDirectory))
            {
                return Repeat(
                    entries.Count,
                    LibraryAssetAvailability.InvalidPath);
            }
            softwareRoot = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(rootDirectory));
        }
        catch (Exception error) when (error is
            ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            return Repeat(
                entries.Count,
                LibraryAssetAvailability.InvalidPath);
        }
        LibraryAssetAvailability rootState =
            ProbeRoot(softwareRoot);
        if (rootState != LibraryAssetAvailability.Available)
            return Repeat(entries.Count, rootState);

        try
        {
            Guid[] ids = entries
                .Select(entry => entry.AssetId!.Value)
                .ToArray();
            await using MediaDesktopDbContext context =
                await contexts.CreateDbContextAsync(
                    cancellationToken);
            MediaAssetRow[] assets = await context.MediaAssets
                .AsNoTracking()
                .Where(row => ids.Contains(row.Id)
                    && row.StorageRoot == LibraryStorageRoot.Software
                    && row.MediaKind == MediaKind.Software)
                .ToArrayAsync(cancellationToken);
            SoftwarePackageRow[] packages =
                await context.SoftwarePackages
                    .AsNoTracking()
                    .Where(row => ids.Contains(row.AssetId))
                    .ToArrayAsync(cancellationToken);
            SoftwarePackageEntryRow[] manifest =
                await context.SoftwarePackageEntries
                    .AsNoTracking()
                    .Where(row => ids.Contains(row.AssetId))
                    .OrderBy(row => row.AssetId)
                    .ThenBy(row => row.RawOrdinal)
                    .ToArrayAsync(cancellationToken);
            var assetsById = assets.ToDictionary(row => row.Id);
            var packagesById =
                packages.ToDictionary(row => row.AssetId);
            var manifestsById = manifest
                .GroupBy(row => row.AssetId)
                .ToDictionary(
                    group => group.Key,
                    group => group.ToArray());
            var results =
                new LibraryAssetAvailability[entries.Count];
            for (int index = 0;
                 index < entries.Count;
                 index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LibraryAvailabilityEntry entry = entries[index];
                if (!assetsById.TryGetValue(
                        entry.AssetId!.Value,
                        out MediaAssetRow? asset)
                    || !packagesById.TryGetValue(
                        entry.AssetId.Value,
                        out SoftwarePackageRow? package))
                {
                    results[index] =
                        LibraryAssetAvailability.Unknown;
                    continue;
                }
                if (!StringComparer.Ordinal.Equals(
                        asset.RelativePath,
                        entry.RelativePath)
                    || !StringComparer.Ordinal.Equals(
                        package.RelativePayloadPath,
                        entry.RelativePath))
                {
                    results[index] =
                        LibraryAssetAvailability.InvalidPath;
                    continue;
                }
                results[index] = ProbeSoftwarePayload(
                    softwareRoot,
                    entry.RelativePath,
                    manifestsById.TryGetValue(
                        entry.AssetId.Value,
                        out SoftwarePackageEntryRow[]? rows)
                            ? rows
                            : []);
            }
            return results;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is
            IOException or UnauthorizedAccessException
            or DbUpdateException or InvalidOperationException)
        {
            return Repeat(
                entries.Count,
                LibraryAssetAvailability.Unknown);
        }
    }

    public async ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
        string libraryDirectory,
        IReadOnlyList<string> relativePaths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        return await ProbeAsync(
            libraryDirectory,
            relativePaths
                .Select(path => new LibraryAvailabilityEntry(
                    path,
                    LibraryAssetEntryKind.File))
                .ToArray(),
            cancellationToken);
    }

    public async ValueTask<IReadOnlyList<LibraryAssetAvailability>>
        ProbeAsync(
            string libraryDirectory,
            IReadOnlyList<LibraryAvailabilityEntry> entries,
            CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryDirectory);
        ArgumentNullException.ThrowIfNull(entries);
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(
            () => Probe(libraryDirectory, entries, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private IReadOnlyList<LibraryAssetAvailability> Probe(
        string libraryDirectory,
        IReadOnlyList<LibraryAvailabilityEntry> entries,
        CancellationToken cancellationToken)
    {
        string root;
        try
        {
            if (!Path.IsPathFullyQualified(libraryDirectory))
            {
                return Repeat(
                    entries.Count,
                    LibraryAssetAvailability.InvalidPath);
            }

            root = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(libraryDirectory));
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return Repeat(
                entries.Count,
                LibraryAssetAvailability.InvalidPath);
        }

        LibraryAssetAvailability rootState = ProbeRoot(root);
        if (rootState != LibraryAssetAvailability.Available)
        {
            return Repeat(entries.Count, rootState);
        }

        string[] filePaths = entries
            .Where(entry =>
                entry.Kind == LibraryAssetEntryKind.File)
            .Select(entry => entry.RelativePath)
            .ToArray();
        var metadata = filePaths.Length <
                LibraryAvailabilityMetadataBatch.MinimumCandidatesPerDirectory
            ? null
            : LibraryAvailabilityMetadataBatch.Create(root, filePaths,
                directory => ProbeAncestors(root, Path.Combine(directory, ".tracefold-availability-guard")) is null,
                enumerate, cancellationToken);
        var result = new LibraryAssetAvailability[entries.Count];
        for (int index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LibraryAvailabilityEntry entry = entries[index];
            result[index] = entry.Kind ==
                LibraryAssetEntryKind.ImageDirectory
                    ? ProbeDirectory(root, entry.RelativePath)
                    : ProbeFile(
                        root,
                        entry.RelativePath,
                        metadata);
        }

        return result;
    }

    private static LibraryAssetAvailability ProbeRoot(string root)
    {
        LibraryAssetAvailability volumeState = ProbeVolume(root);
        if (volumeState != LibraryAssetAvailability.Available)
        {
            return volumeState;
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(root);
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                return LibraryAssetAvailability.InvalidPath;
            }

            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return LibraryAssetAvailability.Unknown;
            }

            using IEnumerator<string> entries =
                Directory.EnumerateFileSystemEntries(root).GetEnumerator();
            _ = entries.MoveNext();
            return LibraryAssetAvailability.Available;
        }
        catch (FileNotFoundException)
        {
            return LibraryAssetAvailability.RootMissing;
        }
        catch (DirectoryNotFoundException)
        {
            return LibraryAssetAvailability.RootMissing;
        }
        catch (UnauthorizedAccessException)
        {
            return LibraryAssetAvailability.AccessDenied;
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }
        catch (IOException)
        {
            return LibraryAssetAvailability.IoUnavailable;
        }
        catch (Exception)
        {
            return LibraryAssetAvailability.Unknown;
        }
    }

    private static LibraryAssetAvailability ProbeVolume(string root)
    {
        string? volumeRoot = Path.GetPathRoot(root);
        if (volumeRoot is null
            || volumeRoot.Length < 2
            || volumeRoot[1] != ':')
        {
            return LibraryAssetAvailability.Available;
        }

        try
        {
            return new DriveInfo(volumeRoot).IsReady
                ? LibraryAssetAvailability.Available
                : LibraryAssetAvailability.VolumeNotReady;
        }
        catch (IOException)
        {
            return LibraryAssetAvailability.VolumeNotReady;
        }
        catch (UnauthorizedAccessException)
        {
            return LibraryAssetAvailability.AccessDenied;
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }
        catch (Exception)
        {
            return LibraryAssetAvailability.Unknown;
        }
    }

    private static LibraryAssetAvailability ProbeFile(
        string root,
        string relativePath,
        LibraryAvailabilityMetadataBatch? metadata)
    {
        string trustedPath;
        try
        {
            if (string.IsNullOrWhiteSpace(relativePath)
                || Path.IsPathRooted(relativePath))
            {
                return LibraryAssetAvailability.InvalidPath;
            }

            trustedPath = ControlledPathGuard.RequireDescendant(
                root,
                Path.Combine(root, relativePath));
        }
        catch (Exception error) when (
            error is ControlledPathException
                or ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }

        LibraryAssetAvailability? ancestorState = ProbeAncestors(
            root,
            trustedPath);
        if (ancestorState.HasValue)
        {
            return ancestorState.Value;
        }

        if (metadata?.HasAvailableHint(trustedPath) == true) return LibraryAssetAvailability.Available;

        try
        {
            FileAttributes attributes = File.GetAttributes(trustedPath);
            return attributes.HasFlag(FileAttributes.Directory)
                || attributes.HasFlag(FileAttributes.ReparsePoint)
                ? LibraryAssetAvailability.InvalidPath
                : LibraryAssetAvailability.Available;
        }
        catch (FileNotFoundException)
        {
            return ConfirmMissing(root);
        }
        catch (DirectoryNotFoundException)
        {
            return ConfirmMissing(root);
        }
        catch (UnauthorizedAccessException)
        {
            return LibraryAssetAvailability.AccessDenied;
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }
        catch (IOException)
        {
            return LibraryAssetAvailability.IoUnavailable;
        }
        catch (Exception)
        {
            return LibraryAssetAvailability.Unknown;
        }
    }

    private static LibraryAssetAvailability ProbeDirectory(
        string root,
        string relativePath)
    {
        string trustedPath;
        try
        {
            if (string.IsNullOrWhiteSpace(relativePath)
                || Path.IsPathRooted(relativePath))
            {
                return LibraryAssetAvailability.InvalidPath;
            }

            trustedPath = ControlledPathGuard.RequireDescendant(
                root,
                Path.Combine(root, relativePath));
        }
        catch (Exception error) when (
            error is ControlledPathException
                or ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }

        LibraryAssetAvailability? ancestorState = ProbeAncestors(
            root,
            trustedPath);
        if (ancestorState.HasValue)
            return ancestorState.Value;

        try
        {
            FileAttributes attributes = File.GetAttributes(trustedPath);
            if (!attributes.HasFlag(FileAttributes.Directory))
                return LibraryAssetAvailability.InvalidPath;
            return attributes.HasFlag(FileAttributes.ReparsePoint)
                ? LibraryAssetAvailability.Unknown
                : LibraryAssetAvailability.Available;
        }
        catch (FileNotFoundException)
        {
            return ConfirmMissing(root);
        }
        catch (DirectoryNotFoundException)
        {
            return ConfirmMissing(root);
        }
        catch (UnauthorizedAccessException)
        {
            return LibraryAssetAvailability.AccessDenied;
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }
        catch (IOException)
        {
            return LibraryAssetAvailability.IoUnavailable;
        }
        catch (Exception)
        {
            return LibraryAssetAvailability.Unknown;
        }
    }

    private static LibraryAssetAvailability ProbeSoftwarePayload(
        string root,
        string relativePayloadPath,
        IReadOnlyList<SoftwarePackageEntryRow> manifest)
    {
        string platformRelativePayloadPath =
            relativePayloadPath.Replace(
                '/',
                Path.DirectorySeparatorChar);
        LibraryAssetAvailability directory = ProbeDirectory(
            root,
            platformRelativePayloadPath);
        if (directory != LibraryAssetAvailability.Available)
            return directory;
        string payloadPath;
        try
        {
            payloadPath = ControlledPathGuard.RequireDescendant(
                root,
                Path.Combine(root, platformRelativePayloadPath));
        }
        catch (Exception error) when (error is
            ControlledPathException or ArgumentException
            or NotSupportedException or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }

        var expected = manifest.ToDictionary(
            row => row.CollisionKey,
            StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        try
        {
            var pending = new Stack<string>();
            pending.Push(payloadPath);
            while (pending.Count != 0)
            {
                string directoryPath = pending.Pop();
                foreach (string path in
                         Directory.EnumerateFileSystemEntries(
                             directoryPath,
                             "*",
                             RecursiveOwnedEnumeration))
                {
                    FileAttributes attributes =
                        File.GetAttributes(path);
                    if (attributes.HasFlag(
                            FileAttributes.ReparsePoint))
                    {
                        return LibraryAssetAvailability.Unknown;
                    }
                    string relative = Path.GetRelativePath(
                            payloadPath,
                            path)
                        .Replace('\\', '/');
                    string key = relative.Normalize(
                            System.Text.NormalizationForm.FormC)
                        .ToUpperInvariant();
                    if (!expected.TryGetValue(
                            key,
                            out SoftwarePackageEntryRow? row)
                        || !StringComparer.Ordinal.Equals(
                            row.RelativePath,
                            relative)
                        || !seen.Add(key))
                    {
                        return LibraryAssetAvailability.Unknown;
                    }
                    bool isDirectory = attributes.HasFlag(
                        FileAttributes.Directory);
                    if (isDirectory)
                    {
                        if (row.Kind !=
                            SoftwareEntryKind.Directory)
                        {
                            return LibraryAssetAvailability.Unknown;
                        }
                        pending.Push(path);
                    }
                    else
                    {
                        if (row.Kind !=
                                SoftwareEntryKind.File
                            || new FileInfo(path).Length
                                != row.Length)
                        {
                            return LibraryAssetAvailability.Unknown;
                        }
                    }
                }
            }
            return seen.Count == expected.Count
                ? LibraryAssetAvailability.Available
                : LibraryAssetAvailability.Unknown;
        }
        catch (UnauthorizedAccessException)
        {
            return LibraryAssetAvailability.AccessDenied;
        }
        catch (IOException)
        {
            return LibraryAssetAvailability.IoUnavailable;
        }
        catch (Exception error) when (error is
            ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            return LibraryAssetAvailability.InvalidPath;
        }
        catch
        {
            return LibraryAssetAvailability.Unknown;
        }
    }

    private static LibraryAssetAvailability? ProbeAncestors(
        string root,
        string trustedPath)
    {
        string? current = Path.GetDirectoryName(trustedPath);
        while (current is not null
            && !StringComparer.OrdinalIgnoreCase.Equals(current, root))
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(current);
                if (!attributes.HasFlag(FileAttributes.Directory))
                {
                    return LibraryAssetAvailability.InvalidPath;
                }

                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return LibraryAssetAvailability.Unknown;
                }
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (UnauthorizedAccessException)
            {
                return LibraryAssetAvailability.AccessDenied;
            }
            catch (Exception error) when (
                error is ArgumentException
                    or NotSupportedException
                    or PathTooLongException)
            {
                return LibraryAssetAvailability.InvalidPath;
            }
            catch (IOException)
            {
                return LibraryAssetAvailability.IoUnavailable;
            }
            catch (Exception)
            {
                return LibraryAssetAvailability.Unknown;
            }

            current = Path.GetDirectoryName(current);
        }

        return current is null
            ? LibraryAssetAvailability.InvalidPath
            : null;
    }

    private static LibraryAssetAvailability ConfirmMissing(string root)
    {
        LibraryAssetAvailability currentRoot = ProbeRoot(root);
        return currentRoot == LibraryAssetAvailability.Available
            ? LibraryAssetAvailability.ConfirmedMissing
            : currentRoot;
    }

    private static LibraryAssetAvailability[] Repeat(
        int count,
        LibraryAssetAvailability value)
    {
        var result = new LibraryAssetAvailability[count];
        Array.Fill(result, value);
        return result;
    }
}
