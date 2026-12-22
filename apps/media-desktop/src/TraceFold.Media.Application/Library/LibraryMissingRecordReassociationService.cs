using Microsoft.Extensions.Logging;

namespace TraceFold.Media.Application.Library;

/// <summary>
/// Validates the explicit one-record reassociation intent and publishes the
/// successful path change. The store independently revalidates every authority
/// and content fact; an earlier candidate Match is never accepted as write
/// permission.
/// </summary>
public sealed class LibraryMissingRecordReassociationService(
    ILibraryMissingRecordReassociationStore store,
    ILibraryActivityNotifier? notifier = null,
    ILogger<LibraryMissingRecordReassociationService>? logger = null)
    : ILibraryMissingRecordReassociationService
{
    public async Task<LibraryMissingReassociationResult> ReassociateAsync(
        LibraryMissingRecordReassociationRequest request,
        CancellationToken cancellationToken)
    {
        string? validationError = Validate(request);
        if (validationError is not null)
        {
            return Rejected(request, validationError);
        }

        LibraryMissingReassociationResult result =
            await store.ReassociateAsync(request, cancellationToken);
        if (result.Status == LibraryMissingReassociationStatus.Reassociated)
        {
            try
            {
                notifier?.Publish(
                    LibraryActivityKind.SingleMetadataChanged,
                    [request.AssetId]);
            }
            catch (Exception notificationError)
            {
                try
                {
                    logger?.LogError(
                        notificationError,
                        "LibraryMissingReassociationNotificationFailed AssetId={AssetId}",
                        request.AssetId);
                }
                catch (Exception)
                {
                    // Diagnostics cannot replace the committed result.
                }
            }
        }

        return result;
    }

    private static string? Validate(
        LibraryMissingRecordReassociationRequest? request)
    {
        if (request is null)
        {
            return LibraryMissingReassociationErrorCodes.InvalidRequest;
        }
        if (request.ExpectedStorageRoot != LibraryStorageRoot.Library)
        {
            return LibraryMissingReassociationErrorCodes.UnsupportedRecord;
        }
        if (request.OperationId == Guid.Empty
            || request.AssetId == Guid.Empty
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0
            || request.ExpectedSize < 0
            || !IsSha256(request.ExpectedSha256)
            || string.IsNullOrWhiteSpace(request.ExpectedActualFilename)
            || string.IsNullOrWhiteSpace(request.ExpectedDisplayName)
            || string.IsNullOrWhiteSpace(request.ExpectedLibraryDirectory)
            || string.IsNullOrWhiteSpace(request.ExpectedRelativePath)
            || string.IsNullOrWhiteSpace(request.TargetRelativePath)
            || string.IsNullOrWhiteSpace(request.CandidatePath))
        {
            return LibraryMissingReassociationErrorCodes.InvalidRequest;
        }

        try
        {
            if (!Path.IsPathFullyQualified(
                    request.ExpectedLibraryDirectory)
                || Path.IsPathRooted(request.ExpectedRelativePath)
                || Path.IsPathRooted(request.TargetRelativePath)
                || !Path.IsPathFullyQualified(request.CandidatePath))
            {
                return LibraryMissingReassociationErrorCodes.InvalidRequest;
            }

            string target = request.TargetRelativePath;
            string[] elements = target.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            if (elements.Length != 1
                || elements[0] is "." or ".."
                || target.Any(char.IsControl)
                || target.Contains(':')
                || !StringComparer.Ordinal.Equals(
                    request.ExpectedActualFilename,
                    request.ExpectedRelativePath)
                || !StringComparer.Ordinal.Equals(
                    target,
                    Path.GetFileName(target))
                || !StringComparer.Ordinal.Equals(
                    target,
                    Path.GetFileName(request.CandidatePath)))
            {
                return LibraryMissingReassociationErrorCodes
                    .TargetNotDirectChild;
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(
                    request.ExpectedRelativePath,
                    target))
            {
                return LibraryMissingReassociationErrorCodes.InvalidRequest;
            }

            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetExtension(request.ExpectedActualFilename),
                    Path.GetExtension(target)))
            {
                return LibraryMissingReassociationErrorCodes
                    .ExtensionMismatch;
            }
        }
        catch (Exception error) when (error is
            ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return LibraryMissingReassociationErrorCodes.InvalidRequest;
        }

        return null;
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 }
        && value.All(Uri.IsHexDigit);

    private static LibraryMissingReassociationResult Rejected(
        LibraryMissingRecordReassociationRequest? request,
        string errorCode) =>
        new(
            LibraryMissingReassociationStatus.Rejected,
            request?.OperationId ?? Guid.Empty,
            request?.AssetId ?? Guid.Empty,
            request?.ExpectedRelativePath,
            request?.TargetRelativePath,
            NewMetadataVersion: null,
            CleanupComplete: true,
            errorCode);
}
