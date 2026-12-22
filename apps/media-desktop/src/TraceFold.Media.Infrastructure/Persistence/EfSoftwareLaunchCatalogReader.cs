using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;

namespace TraceFold.Media.Infrastructure.Persistence;

/// <summary>
/// Reads one committed software package and its ordered launch manifest.
/// The returned snapshot is data only; it grants no root, filesystem or process
/// capability and performs no launch.
/// </summary>
public sealed class EfSoftwareLaunchCatalogReader :
    ISoftwareLaunchCatalogReader
{
    private const int MaximumManifestRows = 65534;
    private const int MaximumLaunchRows = 128;
    private const int MaximumArgumentsPerLaunch = 128;
    private const int MaximumArgumentCharacters = 8192;
    // JSON escaping can expand each UTF-16 code unit to at most six
    // characters; the remaining bound covers quotes, commas and brackets.
    private const int MaximumArgumentsJsonCharacters =
        MaximumArgumentCharacters * 6 + 1024;

    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;

    public EfSoftwareLaunchCatalogReader(
        IDbContextFactory<MediaDesktopDbContext> contextFactory)
    {
        _contexts = contextFactory
            ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
        Guid packageId,
        Guid mediaAssetId,
        CancellationToken cancellationToken)
    {
        if (packageId == Guid.Empty || mediaAssetId == Guid.Empty)
            throw InvalidRequest();
        if (packageId != mediaAssetId)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.IdentityMismatch);

        SoftwareImportStoreResources? resources = null;
        SoftwareLaunchCatalogSnapshot? result = null;
        Exception? primary = null;
        try
        {
            MediaDesktopDbContext context =
                await _contexts.CreateDbContextAsync(cancellationToken);
            resources = new(context);
            _ = await resources.BeginTransactionAsync(
                context,
                cancellationToken);

            SoftwarePackageRow? package = await context
                .SoftwarePackages
                .AsNoTracking()
                .Include(item => item.Asset)
                .SingleOrDefaultAsync(
                    item => item.AssetId == packageId,
                    cancellationToken);
            if (package is not null)
            {
                SoftwareImportOperationRow? import = await context
                    .SoftwareImportOperations
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        item => item.ImportOperationId
                            == package.ImportOperationId,
                        cancellationToken);
                SoftwarePackageEntryRow[] manifestRows =
                    await context.SoftwarePackageEntries
                        .AsNoTracking()
                        .Where(item =>
                            item.AssetId == package.AssetId)
                        .OrderBy(item => item.RawOrdinal)
                        .Take(MaximumManifestRows + 1)
                        .ToArrayAsync(cancellationToken);
                if (manifestRows.Length > MaximumManifestRows)
                    throw BudgetExceeded();

                LaunchRowHeader[] launchHeaders =
                    await context.SoftwareLaunchEntries
                        .AsNoTracking()
                        .Where(item =>
                            item.AssetId == package.AssetId)
                        .OrderBy(item => item.Ordinal)
                        .Take(MaximumLaunchRows + 1)
                        .Select(item => new LaunchRowHeader(
                            item.ArgumentsJson.Length))
                        .ToArrayAsync(cancellationToken);
                if (launchHeaders.Length > MaximumLaunchRows)
                    throw BudgetExceeded();
                foreach (LaunchRowHeader header in launchHeaders)
                {
                    if (header.ArgumentsJsonLength <= 0)
                        throw InvalidManifest(
                            "software.launch.arguments_missing");
                    if (header.ArgumentsJsonLength
                        > MaximumArgumentsJsonCharacters)
                        throw BudgetExceeded();
                }

                SoftwareLaunchEntryRow[] launchRows =
                    await context.SoftwareLaunchEntries
                        .AsNoTracking()
                        .Where(item =>
                            item.AssetId == package.AssetId)
                        .OrderBy(item => item.Ordinal)
                        .Take(MaximumLaunchRows + 1)
                        .ToArrayAsync(cancellationToken);
                result = CreateSnapshot(
                    package,
                    import,
                    manifestRows,
                    launchRows);
            }
        }
        catch (Exception error)
        {
            primary = error;
        }

        Exception? closeFailure = null;
        if (resources is not null)
        {
            try
            {
                await resources.DisposeAsync();
            }
            catch (Exception error)
            {
                closeFailure = error;
            }
        }
        if (closeFailure is not null)
        {
            EfSoftwareImportStore.ThrowCloseUnknown(
                SoftwareImportPhase.ReadOperation,
                resources!,
                primary,
                operation: null,
                closeFailure);
        }
        if (primary is null) return result;
        if (primary is OperationCanceledException
            or SoftwareLaunchException
            or SoftwareImportException)
        {
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        if (primary is JsonException or InvalidDataException)
        {
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.InvalidManifest,
                primary);
        }
        ExceptionDispatchInfo.Capture(primary).Throw();
        throw new InvalidOperationException(
            "software.launch.catalog_read_unreachable");
    }

    private static SoftwareLaunchCatalogSnapshot CreateSnapshot(
        SoftwarePackageRow package,
        SoftwareImportOperationRow? import,
        IReadOnlyList<SoftwarePackageEntryRow> manifestRows,
        IReadOnlyList<SoftwareLaunchEntryRow> launchRows)
    {
        MediaAssetRow asset = package.Asset;
        if (asset is null
            || asset.Id != package.AssetId
            || asset.MediaKind != MediaKind.Software
            || asset.StorageRoot != LibraryStorageRoot.Software
            || !StringComparer.Ordinal.Equals(
                asset.RelativePath,
                package.RelativePayloadPath)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                asset.Sha256,
                package.PayloadSha256)
            || import is null
            || import.ImportOperationId
                != package.ImportOperationId
            || import.PackageId != package.AssetId
            || import.PublicationId != package.PublicationId
            || import.State != SoftwareImportState.Committed
            || import.CommitKnowledge
                != SoftwareImportCommitKnowledge.Confirmed
            || !StringComparer.Ordinal.Equals(
                import.ObservedPayloadRelativePath,
                package.RelativePayloadPath)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                import.PayloadSha256,
                package.PayloadSha256)
            || import.PayloadVersion != package.PayloadVersion
            || import.CommittedAtUtc is null
            || import.PublishedVerifiedAtUtc is null)
        {
            throw InvalidManifest(
                "software.launch.catalog_identity_mismatch");
        }

        SoftwareLaunchManifestEntry[] manifest = manifestRows
            .Select(item => new SoftwareLaunchManifestEntry(
                item.RawOrdinal,
                item.RelativePath,
                item.Kind,
                item.Length,
                item.Sha256))
            .ToArray();
        SoftwareLaunchCatalogEntry[] launchEntries =
            launchRows
                .Select(item =>
                {
                    string?[]? parsedArguments =
                        JsonSerializer.Deserialize<string?[]>(
                            item.ArgumentsJson)
                        ?? throw InvalidManifest(
                            "software.launch.arguments_missing");
                    if (parsedArguments.Any(
                            argument => argument is null))
                    {
                        throw InvalidManifest(
                            "software.launch.argument_null");
                    }
                    if (parsedArguments.Length
                        > MaximumArgumentsPerLaunch)
                    {
                        throw BudgetExceeded();
                    }
                    int totalCharacters = 0;
                    foreach (string? argument in parsedArguments)
                    {
                        totalCharacters = checked(
                            totalCharacters + argument!.Length);
                        if (totalCharacters
                            > MaximumArgumentCharacters)
                            throw BudgetExceeded();
                    }
                    string[] arguments = parsedArguments!;
                    return new SoftwareLaunchCatalogEntry(
                        item.Ordinal,
                        item.RelativeFile,
                        arguments,
                        item.RelativeWorkingDirectory);
                })
                .ToArray();

        return new SoftwareLaunchCatalogSnapshot(
            package.AssetId,
            asset.Id,
            asset.LifecycleState == LibraryLifecycleState.Active,
            asset.MetadataVersion,
            asset.LifecycleVersion,
            import.ImportOperationId,
            package.PublicationId,
            import.IntentFingerprint,
            package.RelativePayloadPath,
            package.PayloadSha256,
            package.PayloadVersion,
            manifest,
            launchEntries);
    }

    private static SoftwareLaunchException InvalidRequest() =>
        new(SoftwareLaunchErrorCode.InvalidRequest);

    private static SoftwareLaunchException InvalidManifest(
        string detail) =>
        new(
            SoftwareLaunchErrorCode.InvalidManifest,
            new InvalidDataException(detail));

    private static SoftwareLaunchException BudgetExceeded() =>
        new(SoftwareLaunchErrorCode.BudgetExceeded);

    private sealed record LaunchRowHeader(
        int ArgumentsJsonLength);
}
