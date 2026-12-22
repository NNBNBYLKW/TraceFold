using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Intake;
using System.Security.Cryptography;

namespace TraceFold.Media.Application.Library;

/// <summary>
/// Read-only comparison of one explicitly selected file with one exact confirmed-missing
/// ordinary Library record. It never changes a path, lifecycle, metadata or file.
/// </summary>
public sealed class LibraryMissingRecordComparisonService(
    ILibraryQueryStore queryStore,
    IDirectorySettingsStore settingsStore,
    ILibraryAvailabilityProbe availabilityProbe,
    ILibraryPathIdentityComparer? pathIdentityComparer = null,
    ILibraryMissingRecordComicVolumeProbe? comicVolumeProbe = null)
    : ILibraryMissingRecordComparisonService
{
    private readonly ILibraryPathIdentityComparer? _pathIdentityComparer =
        pathIdentityComparer;
    private readonly ILibraryMissingRecordComicVolumeProbe? _comicVolumeProbe =
        comicVolumeProbe;

    public async Task<LibraryMissingRecordComparisonResult> CompareAsync(
        LibraryMissingRecordComparisonRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null
            || request.AssetId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ExpectedActualFilename)
            || string.IsNullOrWhiteSpace(request.ExpectedDisplayName)
            || string.IsNullOrWhiteSpace(request.ExpectedLibraryDirectory)
            || string.IsNullOrWhiteSpace(request.ExpectedRelativePath)
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0
            || string.IsNullOrWhiteSpace(request.CandidatePath))
        {
            return Unverifiable(
                request?.AssetId ?? Guid.Empty,
                LibraryMissingCandidateComparisonErrorCodes.InvalidRequest);
        }

        string root;
        string candidate;
        try
        {
            if (!Path.IsPathFullyQualified(request.ExpectedLibraryDirectory)
                || Path.IsPathRooted(request.ExpectedRelativePath)
                || !Path.IsPathFullyQualified(request.CandidatePath))
            {
                return Unverifiable(
                    request.AssetId,
                    LibraryMissingCandidateComparisonErrorCodes.InvalidRequest);
            }
            root = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(request.ExpectedLibraryDirectory));
            candidate = Path.GetFullPath(request.CandidatePath);
        }
        catch (Exception error) when (error is
            ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return Unverifiable(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.InvalidRequest);
        }

        RecordCheck before = await ReadRecordAsync(
            request,
            root,
            cancellationToken);
        if (before.Failure is not null)
        {
            return before.Failure;
        }

        long candidateSize;
        string candidateSha256;
        try
        {
            FileAttributes attributes = File.GetAttributes(candidate);
            if ((attributes & FileAttributes.Directory) != 0
                || (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return Unverifiable(
                    request.AssetId,
                    LibraryMissingCandidateComparisonErrorCodes
                        .CandidateUnavailable,
                    before.Size,
                    before.Sha256,
                    candidatePath: candidate);
            }

            await using var stream = new FileStream(
                candidate,
                new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.Read,
                    Options =
                        FileOptions.Asynchronous | FileOptions.SequentialScan
                });
            candidateSize = stream.Length;
            byte[] hash = await SHA256.HashDataAsync(
                stream,
                cancellationToken);
            candidateSha256 = Convert.ToHexString(hash);
            if (stream.Length != candidateSize)
            {
                return Unverifiable(
                    request.AssetId,
                    LibraryMissingCandidateComparisonErrorCodes.CandidateChanged,
                    before.Size,
                    before.Sha256,
                    candidateSize,
                    candidateSha256,
                    candidatePath: candidate);
            }

            RecordCheck after = await ReadRecordAsync(
                request,
                root,
                cancellationToken);
            if (after.Failure is not null)
            {
                return Unverifiable(
                    request.AssetId,
                    after.Failure.ErrorCode
                        ?? LibraryMissingCandidateComparisonErrorCodes
                            .RecordChanged,
                    after.Failure.ExpectedSize ?? before.Size,
                    after.Failure.ExpectedSha256 ?? before.Sha256,
                    candidateSize,
                    candidateSha256,
                    candidate);
            }
            if (after.Size != before.Size
                || after.Kind != before.Kind
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    after.Sha256,
                    before.Sha256))
            {
                return Unverifiable(
                    request.AssetId,
                    LibraryMissingCandidateComparisonErrorCodes.RecordChanged,
                    after.Size,
                    after.Sha256,
                    candidateSize,
                    candidateSha256,
                    candidate);
            }

            bool matches = candidateSize == after.Size
                && StringComparer.OrdinalIgnoreCase.Equals(
                    candidateSha256,
                    after.Sha256);
            (string? candidateRelativePath,
                string? canonicalCandidatePath,
                string? eligibilityError) =
                await EvaluateReassociationEligibilityAsync(
                    request.AssetId,
                    root,
                    candidate,
                    request.ExpectedActualFilename,
                    request.ExpectedRelativePath,
                    after.Kind!.Value,
                    after.Size!.Value,
                    after.Sha256!,
                    cancellationToken);
            return new LibraryMissingRecordComparisonResult(
                matches
                    ? LibraryMissingCandidateComparisonStatus.Match
                    : LibraryMissingCandidateComparisonStatus.Mismatch,
                request.AssetId,
                after.Size,
                after.Sha256,
                candidateSize,
                candidateSha256,
                canonicalCandidatePath ?? candidate,
                ErrorCode: null,
                CandidateRelativePath: candidateRelativePath,
                ReassociationEligible: matches
                    && eligibilityError is null,
                ReassociationErrorCode: eligibilityError);
        }
        catch (Exception error) when (error is
            IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException)
        {
            return Unverifiable(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.CandidateUnavailable,
                before.Size,
                before.Sha256,
                candidatePath: candidate);
        }
    }

    private async Task<RecordCheck> ReadRecordAsync(
        LibraryMissingRecordComparisonRequest request,
        string expectedRoot,
        CancellationToken cancellationToken)
    {
        LibraryFolders? folders = await settingsStore.LoadAsync(
            cancellationToken);
        if (folders is null
            || string.IsNullOrWhiteSpace(folders.LibraryDirectory))
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.RecordUnverifiable);
        }

        string currentRoot;
        try
        {
            if (!Path.IsPathFullyQualified(folders.LibraryDirectory))
            {
                return RecordCheck.Failed(
                    request.AssetId,
                    LibraryMissingCandidateComparisonErrorCodes
                        .RecordUnverifiable);
            }
            currentRoot = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(folders.LibraryDirectory));
        }
        catch (Exception error) when (error is
            ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes
                    .RecordUnverifiable);
        }
        if (!StringComparer.OrdinalIgnoreCase.Equals(
            expectedRoot,
            currentRoot))
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.RecordChanged);
        }

        LibraryAssetDetailsDto? details = await queryStore.GetDetailsAsync(
            request.AssetId,
            cancellationToken);
        if (details is null)
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.RecordChanged);
        }
        LibraryAssetDto record = details.Card;
        if (record.Id != request.AssetId
            || !StringComparer.Ordinal.Equals(
                record.ActualFilename,
                request.ExpectedActualFilename)
            || !StringComparer.Ordinal.Equals(
                record.DisplayName,
                request.ExpectedDisplayName)
            || !StringComparer.Ordinal.Equals(
                record.RelativePath,
                request.ExpectedRelativePath)
            || record.MetadataVersion != request.ExpectedMetadataVersion
            || record.CreatedAtUtc != request.ExpectedCreatedAtUtc
            || record.LifecycleVersion != request.ExpectedLifecycleVersion
            || record.LifecycleState != LibraryLifecycleState.Active)
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.RecordChanged);
        }
        if (record.StorageRoot != LibraryStorageRoot.Library
            || record.EntryKind != LibraryAssetEntryKind.File)
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.UnsupportedRecord);
        }
        if (!IsSha256(details.Sha256) || details.Size < 0)
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes
                    .RecordUnverifiable,
                details.Size < 0 ? null : details.Size,
                IsSha256(details.Sha256) ? details.Sha256 : null);
        }

        IReadOnlyList<LibraryAssetAvailability> missingStates =
            await availabilityProbe.ProbeAsync(
                currentRoot,
                [request.ExpectedRelativePath],
                cancellationToken);
        if (missingStates.Count != 1
            || missingStates[0] != LibraryAssetAvailability.ConfirmedMissing)
        {
            return RecordCheck.Failed(
                request.AssetId,
                LibraryMissingCandidateComparisonErrorCodes.NotConfirmedMissing,
                details.Size,
                details.Sha256);
        }

        return new(
            details.Size,
            details.Sha256,
            record.MediaKind,
            Failure: null);
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 }
        && value.All(Uri.IsHexDigit);

    private async ValueTask<(
        string? CandidateRelativePath,
        string? CanonicalCandidatePath,
        string? EligibilityError)> EvaluateReassociationEligibilityAsync(
            Guid assetId,
            string libraryRoot,
            string candidatePath,
            string expectedActualFilename,
            string expectedRelativePath,
            MediaKind mediaKind,
            long expectedSize,
            string expectedSha256,
            CancellationToken cancellationToken)
    {
        if (Path.IsPathRooted(expectedRelativePath)
            || expectedRelativePath.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries).Length != 1)
        {
            return (
                null,
                null,
                LibraryMissingReassociationErrorCodes.UnsupportedRecord);
        }

        if (!LibraryMissingRecordReassociationPolicy.SupportsRecord(
                mediaKind,
                expectedActualFilename))
        {
            return (
                null,
                null,
                LibraryMissingReassociationErrorCodes.UnsupportedRecord);
        }

        LibraryPathIdentityResult identity;
        if (_pathIdentityComparer is not null)
        {
            identity = await _pathIdentityComparer
                .CompareDirectChildAsync(
                    libraryRoot,
                    candidatePath,
                    cancellationToken);
        }
        else
        {
            string? directory = Path.GetDirectoryName(candidatePath);
            bool direct = directory is not null
                && StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(directory),
                    libraryRoot);
            bool inside = candidatePath.StartsWith(
                libraryRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
            identity = new(
                direct,
                direct ? Path.GetFileName(candidatePath) : null,
                direct
                    ? null
                    : inside
                        ? LibraryMissingReassociationErrorCodes
                            .TargetNotDirectChild
                        : LibraryMissingReassociationErrorCodes
                            .TargetOutsideRoot);
        }
        if (!identity.IsDirectChild
            || string.IsNullOrWhiteSpace(identity.Filename))
        {
            return (
                null,
                null,
                identity.ErrorCode
                    ?? LibraryMissingReassociationErrorCodes
                        .TargetOutsideRoot);
        }

        string filename = identity.Filename;
        if (string.IsNullOrWhiteSpace(filename)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetExtension(expectedActualFilename),
                Path.GetExtension(filename)))
        {
            return (
                null,
                identity.CanonicalCandidatePath,
                LibraryMissingReassociationErrorCodes.ExtensionMismatch);
        }

        string? canonicalPath = identity.CanonicalCandidatePath
            ?? Path.Combine(libraryRoot, filename);
        if (_comicVolumeProbe is not null)
        {
            if (!await _comicVolumeProbe.IsReassociationEligibleAsync(
                    assetId,
                    mediaKind,
                    expectedActualFilename,
                    expectedSize,
                    expectedSha256,
                    cancellationToken))
            {
                return (
                    null,
                    canonicalPath,
                    LibraryMissingReassociationErrorCodes.UnsupportedRecord);
            }
        }
        else if (mediaKind == MediaKind.Comic)
        {
            return (
                null,
                canonicalPath,
                LibraryMissingReassociationErrorCodes.UnsupportedRecord);
        }

        return (
            filename,
            canonicalPath,
            null);
    }

    private static LibraryMissingRecordComparisonResult Unverifiable(
        Guid assetId,
        string errorCode,
        long? expectedSize = null,
        string? expectedSha256 = null,
        long? candidateSize = null,
        string? candidateSha256 = null,
        string? candidatePath = null) =>
        new(
            LibraryMissingCandidateComparisonStatus.Unverifiable,
            assetId,
            expectedSize,
            expectedSha256,
            candidateSize,
            candidateSha256,
            candidatePath,
            errorCode);

    private sealed record RecordCheck(
        long? Size,
        string? Sha256,
        MediaKind? Kind,
        LibraryMissingRecordComparisonResult? Failure)
    {
        public static RecordCheck Failed(
            Guid assetId,
            string errorCode,
            long? expectedSize = null,
            string? expectedSha256 = null) =>
            new(
                expectedSize,
                expectedSha256,
                Kind: null,
                Failure: Unverifiable(
                    assetId,
                    errorCode,
                    expectedSize,
                    expectedSha256));
    }
}
