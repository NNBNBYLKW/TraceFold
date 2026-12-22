using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Ingest;

public sealed class ExplicitComicFolderImportService(
    ComicDirectoryStager stager,
    DirectoryComicSourceReader directoryReader,
    DirectorySettingsService directorySettings,
    IIngestExecutionService execution,
    IIngestStore ingestStore,
    IExplicitComicFolderImportStore draftStore,
    IMediaOperationCoordinator coordinator,
    IInboxExclusiveWorkGate exclusiveWork,
    IRootIdentityProbe identityProbe,
    ILegacyWriterSession? legacyWriterSession = null,
    IRootClaimLease? managedSpaceLease = null)
    : IExplicitComicFolderImportService
{
    private readonly ComicDirectoryStager _stager = stager
        ?? throw new ArgumentNullException(nameof(stager));
    private readonly DirectoryComicSourceReader _directoryReader =
        directoryReader
        ?? throw new ArgumentNullException(nameof(directoryReader));
    private readonly DirectorySettingsService _directorySettings =
        directorySettings
        ?? throw new ArgumentNullException(nameof(directorySettings));
    private readonly IIngestExecutionService _execution = execution
        ?? throw new ArgumentNullException(nameof(execution));
    private readonly IIngestStore _ingestStore = ingestStore
        ?? throw new ArgumentNullException(nameof(ingestStore));
    private readonly IExplicitComicFolderImportStore _draftStore =
        draftStore
        ?? throw new ArgumentNullException(nameof(draftStore));
    private readonly IMediaOperationCoordinator _coordinator = coordinator
        ?? throw new ArgumentNullException(nameof(coordinator));
    private readonly IInboxExclusiveWorkGate _exclusiveWork =
        exclusiveWork
        ?? throw new ArgumentNullException(nameof(exclusiveWork));
    private readonly IRootIdentityProbe _identityProbe = identityProbe
        ?? throw new ArgumentNullException(nameof(identityProbe));
    private readonly ILegacyWriterSession? _legacyWriterSession =
        legacyWriterSession;
    private readonly IRootClaimLease? _managedSpaceLease =
        managedSpaceLease;

    public InboxExclusiveWorkStatus CoordinationStatus =>
        _exclusiveWork.Status;

    public async Task<ExplicitComicFolderPreview> PreviewFolderAsync(
        string sourceDirectory,
        IReadOnlyList<string>? importPageOrder,
        CancellationToken cancellationToken)
    {
        LibraryFolders folders =
            await RequireFoldersAsync(cancellationToken);
        string source = RequireSourceDirectory(sourceDirectory);
        _ = RejectConfiguredRootOverlap(source, folders);
        string target = RequireSafeFilename(
            Path.GetFileName(
                Path.TrimEndingDirectorySeparator(source)));
        ComicSourceManifest manifest =
            await _directoryReader.IndexOriginalAsync(
                source,
                importPageOrder,
                cancellationToken);
        if (manifest.Kind != ComicSourceKind.ImageDirectory)
            throw new ComicException(ComicErrorCode.ArchiveUnsupported);

        using RootIdentityProbeResult libraryProbe =
            RequireProbe(folders.LibraryDirectory);
        RootIdentitySnapshot library = GetSnapshot(libraryProbe);
        string targetPath = TargetPath(library, target);
        DateTimeOffset sourceLastWriteTimeUtc =
            new(
                DateTime.SpecifyKind(
                    Directory.GetLastWriteTimeUtc(source),
                    DateTimeKind.Utc));
        string contextFingerprint =
            CurrentContextFingerprint(folders);
        return new ExplicitComicFolderPreview(
            source,
            target,
            manifest,
            Fingerprint(
                source,
                folders,
                manifest,
                contextFingerprint,
                importPageOrder is not null),
            sourceLastWriteTimeUtc,
            !PathEntryExists(targetPath),
            importPageOrder is not null);
    }

    public async Task<ExplicitComicFolderImportResult> ImportPreviewAsync(
        ExplicitComicFolderPreview preview,
        ExplicitComicFolderImportConfirmation confirmation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(confirmation);
        if (!confirmation.ConfirmImport
            || !StringComparer.Ordinal.Equals(
                confirmation.ReviewFingerprint,
                preview.ReviewFingerprint))
        {
            return Result(
                ExplicitComicFolderImportOutcome.Invalid,
                "explicit_import.confirmation_invalid",
                confirmation.TargetFilename);
        }

        IMediaOperationLease mediaLease;
        try
        {
            mediaLease = _coordinator.Begin(cancellationToken);
        }
        catch (MediaOperationRejectedException)
        {
            return Result(
                ExplicitComicFolderImportOutcome.ShuttingDown,
                "explicit_import.shutting_down",
                confirmation.TargetFilename);
        }

        await using (mediaLease)
        {
            CancellationToken operationToken = mediaLease.CancellationToken;
            Guid? draftId = null;
            Guid? createdOperationId = null;
            ComicDirectoryStagingLease? stageLease = null;
            string targetFilename = confirmation.TargetFilename;
            try
            {
                await using IAsyncDisposable exclusiveLease =
                    await _exclusiveWork.EnterAsync(
                        InboxExclusiveWorkKind.ExplicitImport,
                        operationToken);
                LibraryFolders folders =
                    await RequireFoldersAsync(operationToken);
                string source = RequireSourceDirectory(
                    preview.SourceDirectory);
                RootIdentitySnapshot sourceIdentity =
                    RejectConfiguredRootOverlap(
                        source,
                        folders);
                if (!StringComparer.Ordinal.Equals(
                        preview.ReviewFingerprint,
                        Fingerprint(
                            source,
                            folders,
                            preview.Manifest,
                            CurrentContextFingerprint(folders),
                            preview.InitialDisplayUsesManifestOrder)))
                {
                    return Result(
                        ExplicitComicFolderImportOutcome.PreviewExpired,
                        "explicit_import.preview_expired",
                        targetFilename);
                }

                ComicSourceManifest current =
                    await _directoryReader.IndexAsync(
                        source,
                        preview.Manifest.Pages
                            .Select(page => page.RelativePath)
                            .ToArray(),
                        operationToken);
                if (!ManifestPayloadsEqual(
                        current,
                        preview.Manifest,
                        comparePageTimes: false))
                {
                    return Result(
                        ExplicitComicFolderImportOutcome.SourceChanged,
                        "explicit_import.source_changed",
                        targetFilename);
                }

                targetFilename = RequireSafeFilename(
                    confirmation.TargetFilename);
                using RootIdentityProbeResult libraryProbe =
                    RequireProbe(folders.LibraryDirectory);
                using RootIdentityProbeResult workProbe =
                    RequireProbe(folders.WorkDirectory);
                RootIdentitySnapshot library = GetSnapshot(libraryProbe);
                RootIdentitySnapshot work = GetSnapshot(workProbe);
                if (_stager.StagingKind
                        == ComicSourceStagingKind.TemporaryWork
                    && library.Identity.VolumeSerialNumber
                        != work.Identity.VolumeSerialNumber)
                {
                    return Result(
                        ExplicitComicFolderImportOutcome.Failed,
                        "explicit_import.same_volume_required",
                        targetFilename);
                }

                WriterSessionReference writer =
                    RequireCurrentWriterReference();
                ComicDirectoryStager staging = _stager;
                if (_stager.StagingKind
                        == ComicSourceStagingKind.TemporaryWork
                    && writer.Kind == WriterOwnerKind.Legacy
                    && _legacyWriterSession is { } legacyWriter
                    && _managedSpaceLease is null)
                {
                    // Legacy startup TemporaryWork is anchored to its startup
                    // default work root, while publication binds to the current
                    // configured Work root. Use the live session's current
                    // Library role for this confirmation instead.
                    staging = _stager.ForLegacyLibraryIncoming(
                        legacyWriter,
                        library.CanonicalPath);
                }

                var explicitIntent =
                    new ExplicitComicFolderImportIntent(
                        sourceIdentity.CanonicalPath,
                        sourceIdentity.Identity,
                        library.CanonicalPath,
                        library.Identity,
                        targetFilename,
                        preview.ReviewFingerprint,
                        writer.Kind,
                        writer.LegacyOwnerInstanceId?.Value,
                        writer.ManagedSpaceId?.Value,
                        writer.ProcessEpoch,
                        writer.Kind == WriterOwnerKind.Legacy
                            ? writer.LeaseId
                            : null,
                        writer.Kind == WriterOwnerKind.Managed
                            ? writer.LeaseId
                            : null,
                        writer.Kind == WriterOwnerKind.Managed
                            ? _managedSpaceLease?.Reference
                                .RootIdentity
                            : null,
                        preview.InitialDisplayUsesManifestOrder);
                string targetPath = TargetPath(
                    library,
                    targetFilename);
                if (PathEntryExists(targetPath))
                {
                    return Result(
                        ExplicitComicFolderImportOutcome.Conflict,
                        "explicit_import.target_exists",
                        targetFilename);
                }

                // Persist the hidden draft first; the executor then durably
                // creates the ingest operation and intent before the stager's
                // pre-copy callback is allowed to create any payload file.
                draftId = await _draftStore.CreateDraftAsync(
                    targetFilename,
                    operationToken);
                var input = new PreparedIngestInput(
                    IngestCleanupKind.ProcessingOutput,
                    source,
                    preview.Manifest.SourceLength,
                    preview.SourceLastWriteTimeUtc,
                    preview.Manifest.SourceSha256,
                    []);
                var preparation = new IngestPreparation(
                    draftId.Value,
                    MediaKind.Comic,
                    source,
                    preview.Manifest.SourceLength,
                    preview.SourceLastWriteTimeUtc,
                    preview.Manifest.SourceSha256,
                    targetFilename,
                    targetFilename,
                    [],
                    null,
                    [],
                    0,
                    input,
                    preview.Manifest,
                    ExplicitImportIntent:
                        explicitIntent);
                IngestResult ingested;
                Exception? executionPrimary = null;
                try
                {
                    ingested =
                        await _execution.ExecuteComicSourceAsync(
                            preparation,
                            IngestExecutionPlan.Create(
                                targetFilename),
                            folders,
                            async (operation, token) =>
                            {
                                createdOperationId = operation.Id;
                                stageLease =
                                    await staging.StageAsync(
                                        new ComicSourceLocation(
                                            ComicSourceKind
                                                .ImageDirectory,
                                            source,
                                            ExpectedSourceSha256:
                                                preview.Manifest
                                                    .SourceSha256,
                                            ExpectedSourceLength:
                                                preview.Manifest
                                                    .SourceLength,
                                            ImportPageOrder:
                                                preview.Manifest.Pages
                                                    .Select(page =>
                                                        page.RelativePath)
                                                    .ToArray(),
                                            TimeCapture:
                                                ComicSourceTimeCapture
                                                    .None),
                                        preview.Manifest,
                                        async (
                                            registration,
                                            callbackToken) =>
                                        {
                                            await _ingestStore
                                                .AssignComicSourceStagingAsync(
                                                    operation.Id,
                                                    new
                                                        ComicSourcePreCopyRegistration(
                                                            registration
                                                                .StageOperationId,
                                                            registration
                                                                .StagingKind,
                                                            registration
                                                                .StageRootPath,
                                                            registration
                                                                .StageRootIdentity,
                                                            registration
                                                                .PayloadPath,
                                                            registration
                                                                .PayloadIdentity,
                                                            registration
                                                                .Manifest,
                                                            operation.Id),
                                                    callbackToken);
                                        },
                                        token);
                                return new
                                    OwnedComicDirectoryStagingCapability(
                                        stageLease);
                            },
                            operationToken);
                }
                catch (Exception error)
                {
                    executionPrimary = error;
                    throw;
                }
                finally
                {
                    if (stageLease is not null)
                    {
                        try
                        {
                            await stageLease.DisposeAsync();
                        }
                        catch (Exception cleanup)
                        {
                            if (executionPrimary is not null)
                            {
                                executionPrimary.Data[
                                    "explicit_import.execution_cleanup_failure"] =
                                    cleanup;
                            }
                            else
                            {
                                throw;
                            }
                        }
                    }
                }
                if (ingested.OperationId is null)
                    await DiscardDraftAsync(draftId.Value);
                return Map(ingested, targetFilename);
            }
            catch (OperationCanceledException canceled)
            {
                ActiveOperationLookup lookup =
                    await FindActiveOperationAsync(draftId);
                if (lookup.CanDiscard
                    && createdOperationId is null
                    && draftId is Guid unstarted)
                    await DiscardDraftAsync(unstarted);
                if (lookup.Error is not null)
                {
                    canceled.Data[
                        "explicit_import.operation_lookup_failure"] =
                        lookup.Error;
                }
                return Result(
                    cancellationToken.IsCancellationRequested
                        ? ExplicitComicFolderImportOutcome.Cancelled
                        : ExplicitComicFolderImportOutcome.ShuttingDown,
                    cancellationToken.IsCancellationRequested
                        ? "explicit_import.cancelled"
                        : "explicit_import.shutting_down",
                    targetFilename,
                    lookup.OperationId
                        ?? createdOperationId);
            }
            catch (Exception error)
            {
                ActiveOperationLookup lookup =
                    await FindActiveOperationAsync(draftId);
                if (lookup.CanDiscard
                    && createdOperationId is null
                    && draftId is Guid unstarted)
                    await DiscardDraftAsync(unstarted);
                if (lookup.Error is not null)
                {
                    error.Data[
                        "explicit_import.operation_lookup_failure"] =
                        lookup.Error;
                }
                return Result(
                    ErrorOutcome(error),
                    ErrorCode(error),
                    targetFilename,
                    lookup.OperationId
                        ?? createdOperationId);
            }
        }
    }

    private async Task<LibraryFolders> RequireFoldersAsync(
        CancellationToken cancellationToken)
    {
        LibraryFolders? folders =
            await _directorySettings.LoadAsync(cancellationToken);
        if (folders is null)
            throw new IngestInputException(
                "explicit_import.not_ready");
        DirectorySettingsResult validation =
            await _directorySettings.ValidateAsync(
                folders,
                cancellationToken);
        return validation.Succeeded
            && validation.Folders is not null
                ? validation.Folders
                : throw new IngestInputException(
                    "explicit_import.not_ready");
    }

    private RootIdentitySnapshot RejectConfiguredRootOverlap(
        string source,
        LibraryFolders folders)
    {
        using RootIdentityProbeResult sourceProbe =
            RequireProbe(source);
        RootIdentitySnapshot sourceIdentity =
            GetSnapshot(sourceProbe);
        using RootIdentityProbeResult inboxProbe =
            RequireProbe(folders.InboxDirectory);
        if (SameOrContains(
                sourceIdentity,
                GetSnapshot(inboxProbe)))
        {
            throw new InvalidOperationException(
                "explicit_import.source_contains_inbox");
        }

        foreach (string configuredRoot in new[]
                 {
                     folders.LibraryDirectory,
                     folders.WorkDirectory
                 })
        {
            using RootIdentityProbeResult rootProbe =
                RequireProbe(configuredRoot);
            if (Overlaps(
                    sourceIdentity,
                    GetSnapshot(rootProbe)))
            {
                throw new InvalidOperationException(
                    "explicit_import.source_overlaps_configured_roots");
            }
        }

        return sourceIdentity;
    }

    private string CurrentContextFingerprint(LibraryFolders folders)
    {
        WriterSessionReference writer =
            RequireCurrentWriterReference();
        (string Role, string Path)[] configured =
        [
            ("inbox", folders.InboxDirectory),
            ("library", folders.LibraryDirectory),
            ("work", folders.WorkDirectory)
        ];
        var roots = new List<object>(configured.Length);
        foreach ((string role, string path) in configured)
        {
            using RootIdentityProbeResult probe =
                RequireProbe(path);
            RootIdentitySnapshot root = GetSnapshot(probe);
            roots.Add(new
            {
                role,
                root.CanonicalPath,
                root.Identity.VolumeSerialNumber,
                root.Identity.FileId
            });
        }

        return JsonSerializer.Serialize(new
        {
            writerKind = writer.Kind,
            legacyOwner =
                writer.LegacyOwnerInstanceId?.Value,
            managedSpace =
                writer.ManagedSpaceId?.ToString(),
            processEpoch = writer.ProcessEpoch,
            lease = writer.LeaseId,
            managedClaim =
                _managedSpaceLease?.Reference.ClaimId,
            managedRoot =
                _managedSpaceLease?.Reference.RootIdentity,
            roots
        });
    }

    private WriterSessionReference RequireCurrentWriterReference()
    {
        if (_legacyWriterSession is not null
            && _managedSpaceLease is not null)
        {
            throw new InvalidOperationException(
                "explicit_import.multiple_space_sessions");
        }

        WriterSessionReference? writer = _legacyWriterSession?.Reference
            ?? (_managedSpaceLease is null
                ? null
                : WriterSessionReference.ForManaged(
                    _managedSpaceLease.Reference.SpaceId,
                    _managedSpaceLease.Reference.ProcessEpoch,
                    _managedSpaceLease.Reference.ClaimId));
        if (writer is null
            || writer.Kind is not (
                WriterOwnerKind.Legacy
                or WriterOwnerKind.Managed)
            || writer.ProcessEpoch == Guid.Empty
            || writer.LeaseId == Guid.Empty
            || writer.Kind == WriterOwnerKind.Legacy
                && writer.LegacyOwnerInstanceId?.IsAssigned != true
            || writer.Kind == WriterOwnerKind.Managed
                && writer.ManagedSpaceId?.IsAssigned != true)
        {
            throw new IngestInputException(
                "explicit_import.not_ready");
        }

        return writer;
    }

    private RootIdentityProbeResult RequireProbe(string path)
    {
        RootIdentityProbeResult result = _identityProbe.Probe(path);
        if (result.State
                == RootIdentityProbeState.VerifiedExistingDirectory
            && result.Handle is
                { Snapshot.AncestryVerified: true })
            return result;
        result.Dispose();
        throw new IOException(
            "explicit_import.physical_identity_unavailable");
    }

    private static RootIdentitySnapshot GetSnapshot(
        RootIdentityProbeResult result) =>
        result.Handle?.Snapshot
        ?? throw new IOException(
            "explicit_import.physical_identity_unavailable");

    private static bool Overlaps(
        RootIdentitySnapshot first,
        RootIdentitySnapshot second) =>
        first.Identity == second.Identity
        || first.AncestorIdentities.Contains(second.Identity)
        || second.AncestorIdentities.Contains(first.Identity);

    private static bool SameOrContains(
        RootIdentitySnapshot container,
        RootIdentitySnapshot candidate) =>
        container.Identity == candidate.Identity
        || candidate.AncestorIdentities.Contains(container.Identity);

    private static string TargetPath(
        RootIdentitySnapshot library,
        string targetFilename) =>
        ControlledPathGuard.RequireDirectChild(
            library.CanonicalPath,
            Path.Combine(
                library.CanonicalPath,
                targetFilename));

    private static string RequireSourceDirectory(string sourceDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory)
            || !Path.IsPathFullyQualified(sourceDirectory))
            throw new ArgumentException(
                "A fully-qualified comic source directory is required.",
                nameof(sourceDirectory));
        string source = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(sourceDirectory));
        if (!Directory.Exists(source)
            || (File.GetAttributes(source)
                & FileAttributes.ReparsePoint) != 0)
            throw new IOException(
                "The selected comic directory is unavailable.");
        return source;
    }

    private static string RequireSafeFilename(string filename)
    {
        if (string.IsNullOrWhiteSpace(filename)
            || Path.IsPathRooted(filename)
            || filename is "." or ".."
            || filename.EndsWith(' ')
            || filename.EndsWith('.')
            || filename.Contains(':', StringComparison.Ordinal)
            || filename.IndexOfAny(
                [Path.DirectorySeparatorChar,
                 Path.AltDirectorySeparatorChar]) >= 0
            || filename.IndexOfAny(
                Path.GetInvalidFileNameChars()) >= 0
            || !StringComparer.Ordinal.Equals(
                Path.GetFileName(filename),
                filename))
            throw new ArgumentException(
                "A safe target filename is required.",
                nameof(filename));
        return filename;
    }

    private static string Fingerprint(
        string source,
        LibraryFolders folders,
        ComicSourceManifest manifest,
        string contextFingerprint,
        bool initialDisplayUsesManifestOrder)
    {
        string payload = JsonSerializer.Serialize(new
        {
            source,
            folders,
            manifest,
            contextFingerprint,
            initialDisplayUsesManifestOrder
        });
        return Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(payload)));
    }

    private static bool ManifestPayloadsEqual(
        ComicSourceManifest left,
        ComicSourceManifest right,
        bool comparePageTimes)
    {
        if (left.Kind != right.Kind
            || !StringComparer.OrdinalIgnoreCase.Equals(
                left.SourceSha256,
                right.SourceSha256)
            || left.SourceLength != right.SourceLength
            || !left.Pages.SequenceEqual(right.Pages)
            || (left.DirectoryFiles is null)
                != (right.DirectoryFiles is null)
            || (left.Directories is null)
                != (right.Directories is null)
            || left.DirectoryFiles is not null
                && !left.DirectoryFiles.SequenceEqual(
                    right.DirectoryFiles!)
            || left.Directories is not null
                && !left.Directories.SequenceEqual(
                    right.Directories!))
            return false;
        return !comparePageTimes
            || left.PageTimes
                .OrderBy(item => item.Key)
                .SequenceEqual(
                    right.PageTimes.OrderBy(item => item.Key));
    }

    private static bool PathEntryExists(string path) =>
        File.Exists(path) || Directory.Exists(path);

    private async Task<ActiveOperationLookup> FindActiveOperationAsync(
        Guid? draftId)
    {
        if (draftId is not Guid required)
            return ActiveOperationLookup.ConfirmedNotStarted();
        try
        {
            IngestOperationRecord? operation =
                await _ingestStore.FindActiveAsync(
                    required,
                    CancellationToken.None);
            return operation is null
                ? ActiveOperationLookup.ConfirmedNotStarted()
                : ActiveOperationLookup.Found(operation.Id);
        }
        catch (Exception error)
        {
            return ActiveOperationLookup.Unknown(error);
        }
    }

    private async Task DiscardDraftAsync(Guid draftId)
    {
        try
        {
            await _draftStore.DiscardDraftAsync(
                draftId,
                CancellationToken.None);
        }
        catch
        {
            // The draft is hidden from Inbox queries and remains ledger evidence.
        }
    }

    private static ExplicitComicFolderImportOutcome ErrorOutcome(
        Exception error) =>
        error switch
        {
            IngestInputException
                { ErrorCode: "explicit_import.not_ready" } =>
                ExplicitComicFolderImportOutcome.NotReady,
            ArgumentException =>
                ExplicitComicFolderImportOutcome.Invalid,
            ComicException
                { Code: ComicErrorCode.SourceChanged } =>
                ExplicitComicFolderImportOutcome.SourceChanged,
            InvalidOperationException
                {
                    Message:
                        "explicit_import.source_overlaps_configured_roots"
                        or "explicit_import.source_contains_inbox"
                } =>
                ExplicitComicFolderImportOutcome.Invalid,
            _ => ExplicitComicFolderImportOutcome.Failed
        };

    private static string ErrorCode(Exception error) =>
        error switch
        {
            IngestInputException input => input.ErrorCode,
            ComicException comic => comic.Code,
            ComicDirectoryStagingException =>
                "explicit_import.stage_failed",
            ControlledPathException =>
                "explicit_import.path_invalid",
            InvalidOperationException
                {
                    Message:
                        "explicit_import.source_overlaps_configured_roots"
                        or "explicit_import.source_contains_inbox"
                } invalidOperation =>
                invalidOperation.Message,
            ArgumentException =>
                "explicit_import.invalid_request",
            UnauthorizedAccessException =>
                "explicit_import.source_unavailable",
            IOException =>
                "explicit_import.source_unavailable",
            _ => "explicit_import.failed"
        };

    private static ExplicitComicFolderImportResult Map(
        IngestResult result,
        string targetFilename) =>
        result.Outcome switch
        {
            IngestOutcome.Completed => Result(
                ExplicitComicFolderImportOutcome.Completed,
                null,
                targetFilename,
                result.OperationId,
                result.AssetId),
            IngestOutcome.CleanupPending => Result(
                ExplicitComicFolderImportOutcome.CleanupPending,
                result.Message,
                targetFilename,
                result.OperationId,
                result.AssetId),
            IngestOutcome.ConflictBlocked
                or IngestOutcome.ConflictChanged => Result(
                    ExplicitComicFolderImportOutcome.Conflict,
                    result.Message,
                    targetFilename,
                    result.OperationId,
                    result.AssetId),
            IngestOutcome.SourceMissing
                or IngestOutcome.SourceChanged => Result(
                    ExplicitComicFolderImportOutcome.SourceChanged,
                    result.Message,
                    targetFilename,
                    result.OperationId,
                    result.AssetId),
            IngestOutcome.NotReady
                or IngestOutcome.RequiresProcessing
                or IngestOutcome.InProgress => Result(
                    ExplicitComicFolderImportOutcome.NotReady,
                    result.Message,
                    targetFilename,
                    result.OperationId,
                    result.AssetId),
            IngestOutcome.ShuttingDown => Result(
                ExplicitComicFolderImportOutcome.ShuttingDown,
                result.Message,
                targetFilename,
                result.OperationId,
                result.AssetId),
            _ => Result(
                ExplicitComicFolderImportOutcome.Failed,
                result.Message,
                targetFilename,
                result.OperationId,
                result.AssetId)
        };

    private static ExplicitComicFolderImportResult Result(
        ExplicitComicFolderImportOutcome outcome,
        string? errorCode,
        string targetFilename,
        Guid? operationId = null,
        Guid? assetId = null) =>
        new(
            outcome,
            errorCode,
            operationId,
            assetId,
            targetFilename);

    private enum ActiveOperationLookupState
    {
        ConfirmedNotStarted,
        Found,
        Unknown
    }

    private sealed record ActiveOperationLookup(
        ActiveOperationLookupState State,
        Guid? OperationId,
        Exception? Error)
    {
        public bool CanDiscard =>
            State == ActiveOperationLookupState.ConfirmedNotStarted;

        public static ActiveOperationLookup ConfirmedNotStarted() =>
            new(
                ActiveOperationLookupState.ConfirmedNotStarted,
                null,
                null);

        public static ActiveOperationLookup Found(Guid operationId) =>
            new(
                ActiveOperationLookupState.Found,
                operationId,
                null);

        public static ActiveOperationLookup Unknown(Exception error) =>
            new(
                ActiveOperationLookupState.Unknown,
                null,
                error);
    }
}
