using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Settings;

namespace TraceFold.Media.Application.Library;

public sealed class LibraryMissingRecordService(
    ILibraryQueryStore queryStore,
    IDirectorySettingsStore settingsStore,
    ILibraryAvailabilityProbe availabilityProbe,
    ILibraryMissingRecordStore removalStore,
    ILibraryActivityNotifier? notifier = null,
    ILogger<LibraryMissingRecordService>? logger = null)
    : ILibraryMissingRecordService
{
    private readonly ILogger<LibraryMissingRecordService>? _logger = logger;

    public async Task<LibraryMissingRecordListDto> SearchAsync(
        LibraryMissingRecordQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        LibraryFolders? folders = await settingsStore.LoadAsync(cancellationToken);
        if (folders is null)
        {
            return new LibraryMissingRecordListDto(null, 0, []);
        }

        IReadOnlyList<LibraryAssetDto> cards = await queryStore.SearchAsync(
            LibraryQuery.Default,
            cancellationToken);
        // This legacy removal route has only Library-file/Comic capabilities.
        // Software packages require their own whole-package policy, never FileMissing.
        cards = cards.Where(card => card.StorageRoot == LibraryStorageRoot.Library
            && card.EntryKind != LibraryAssetEntryKind.SoftwarePackage && card.MediaKind != Intake.MediaKind.Software).ToArray();
        if (cards.Count == 0)
        {
            return new LibraryMissingRecordListDto(
                folders.LibraryDirectory,
                0,
                []);
        }

        string[] relativePaths = cards
            .Select(card => card.RelativePath ?? string.Empty)
            .ToArray();
        IReadOnlyList<LibraryAssetAvailability> states =
            await availabilityProbe.ProbeAsync(
                folders.LibraryDirectory,
                relativePaths,
                cancellationToken);

        var confirmedMissing = new List<LibraryMissingRecordDto>();
        for (int index = 0; index < cards.Count; index++)
        {
            LibraryAssetDto card = cards[index];
            LibraryAssetAvailability state = index < states.Count
                ? states[index]
                : LibraryAssetAvailability.Unknown;
            if (state != LibraryAssetAvailability.ConfirmedMissing
                || string.IsNullOrWhiteSpace(card.RelativePath))
            {
                continue;
            }

            confirmedMissing.Add(new LibraryMissingRecordDto(
                card.Id,
                card.ActualFilename,
                card.DisplayName,
                card.RelativePath,
                card.MetadataVersion,
                card.CreatedAtUtc,
                card.LifecycleVersion,
                card.EntryKind));
        }

        int totalCount = confirmedMissing.Count;
        IReadOnlyList<LibraryMissingRecordDto> items;
        if (query.NormalizedSearchText is string searchText)
        {
            items = confirmedMissing
                .Where(item =>
                    item.ActualFilename.Contains(
                        searchText,
                        StringComparison.OrdinalIgnoreCase)
                    || item.DisplayName.Contains(
                        searchText,
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        else
        {
            items = confirmedMissing.ToArray();
        }

        return new LibraryMissingRecordListDto(
            folders.LibraryDirectory,
            totalCount,
            Array.AsReadOnly(items.ToArray()));
    }

    public async Task<LibraryRemoveMissingResult> RemoveAsync(
        LibraryRemoveMissingRequest request,
        CancellationToken cancellationToken)
    {
        string? validationError = Validate(request);
        if (validationError is not null)
        {
            return new LibraryRemoveMissingResult(false, validationError);
        }

        LibraryRemoveMissingResult result = await removalStore.RemoveAsync(
            request,
            cancellationToken);
        if (result.Succeeded)
        {
            try
            {
                notifier?.Publish(
                    LibraryActivityKind.LibraryRecordRemoved,
                    [request.AssetId]);
            }
            catch (Exception notificationError)
            {
                try
                {
                    _logger?.LogError(
                        notificationError,
                        "LibraryRecordRemovedNotificationFailed AssetId={AssetId}",
                        request.AssetId);
                }
                catch (Exception)
                {
                    // Diagnostic logging cannot replace the committed result.
                }
            }
        }

        return result;
    }

    private static string? Validate(LibraryRemoveMissingRequest? request)
    {
        if (request is not null && request.ExpectedStorageRoot != LibraryStorageRoot.Library)
            return LibraryMissingRemoveErrorCodes.UnsupportedStorage;
        if (request is null
            || request.AssetId == Guid.Empty
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0
            || string.IsNullOrWhiteSpace(request.ExpectedLibraryDirectory)
            || string.IsNullOrWhiteSpace(request.ExpectedRelativePath))
        {
            return LibraryMissingRemoveErrorCodes.InvalidRequest;
        }

        try
        {
            if (!Path.IsPathFullyQualified(request.ExpectedLibraryDirectory)
                || Path.IsPathRooted(request.ExpectedRelativePath))
            {
                return LibraryMissingRemoveErrorCodes.InvalidRequest;
            }

            string[] segments = request.ExpectedRelativePath.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            return segments.Length == 0
                || segments.Any(segment => segment is "." or "..")
                    ? LibraryMissingRemoveErrorCodes.InvalidRequest
                    : null;
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return LibraryMissingRemoveErrorCodes.InvalidRequest;
        }
    }
}
