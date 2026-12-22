using System.Buffers;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Creates a complete software payload only below a genuine live managed
/// TemporaryWork operation. Source/target observations are not write grants.
/// </summary>
public sealed class SoftwarePackageStager : ISoftwarePackageStager
{
    private const string CloseFailureDataKey =
        "software.staging.close_failures";
    internal const string PayloadDirectoryName = "payload";
    private static readonly EnumerationOptions SourceEnumeration = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = 0
    };
    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private readonly ISoftwarePackageInspector _inspector;
    private readonly IRootIdentityProbe _probe;
    internal Func<string, Exception?>? DeleteFaultForFixture { get; init; }
    internal Func<string, Exception?>? CopyFaultForFixture { get; init; }
    internal Func<string, Func<ValueTask>, Func<bool>?,
        SoftwarePendingClose?>? PendingCloseFactoryForFixture
    {
        get;
        init;
    }

    public SoftwarePackageStager(
        ISoftwarePackageInspector? inspector = null,
        IRootIdentityProbe? probe = null)
    {
        _inspector = inspector ?? new SoftwarePackageInspector();
        _probe = probe ?? new Win32RootIdentityResolver();
    }

    public ValueTask<ISoftwareStagedPackage> StageManagedAsync(
        IRootClaimLease managedLease,
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        CancellationToken cancellationToken) =>
        StageManagedCoreAsync(managedLease, source, limits, beforeCopyAsync: null,
            retainOnBeforeCopyFailure: false, cancellationToken);

    public ValueTask<ISoftwareStagedPackage> StageManagedAsync(
        IRootClaimLease managedLease,
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        Func<SoftwareStagingAssociation, CancellationToken, ValueTask>
            beforeCopyAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(beforeCopyAsync);
        return StageManagedCoreAsync(managedLease, source, limits,
            async (association, _, token) =>
                await beforeCopyAsync(association, token).ConfigureAwait(false),
            retainOnBeforeCopyFailure: false, cancellationToken);
    }

    public ValueTask<ISoftwareStagedPackage> StageManagedAsync(
        IRootClaimLease managedLease,
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        Func<SoftwareStagingAssociation, IAsyncDisposable, CancellationToken,
            ValueTask> beforeCopyAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(beforeCopyAsync);
        return StageManagedCoreAsync(managedLease, source, limits, beforeCopyAsync,
            retainOnBeforeCopyFailure: true, cancellationToken);
    }

    private async ValueTask<ISoftwareStagedPackage> StageManagedCoreAsync(
        IRootClaimLease managedLease,
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        Func<SoftwareStagingAssociation, IAsyncDisposable, CancellationToken,
            ValueTask>?
            beforeCopyAsync,
        bool retainOnBeforeCopyFailure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(managedLease);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        if (managedLease is not IManagedSpaceOperations operations)
            throw Failure(SoftwareStagingErrorCode.LeaseRequired,
                SoftwareStagingPhase.AcquireOperation);

        SoftwareStagingPhase phase = SoftwareStagingPhase.ValidateSource;
        SoftwarePackagePreview freshSource = await InspectSourceAsync(source, limits,
            cancellationToken).ConfigureAwait(false);
        RequireSourceIdentity(source, freshSource);
        SoftwareTargetPayload expected =
            SoftwareTargetPayloadPlanner.Create(freshSource, limits);

        IManagedSpaceOperation? operation = null;
        SoftwareStagedPackage? staged = null;
        SoftwareDirectoryGuard? sourceDirectoryGuard = null;
        SoftwareDirectoryGuard? workParentGuard = null;
        string? operationRootPath = null;
        string? payloadPath = null;
        bool beforeCopyAttempted = false;
        bool beforeCopyCompleted = false;
        try
        {
            phase = SoftwareStagingPhase.ValidateOperation;
            sourceDirectoryGuard = ProbeSourceDirectory(freshSource, phase);
            string workParentPath = Path.Combine(
                managedLease.Context.DataRoot.CanonicalPath,
                SpaceDescriptorContract.WorkDirectory);
            ControlledReparseGuard.RejectPath(
                managedLease.Context.DataRoot.CanonicalPath, workParentPath,
                includeCandidate: true);
            workParentGuard = ProbeDirectory(
                workParentPath, SoftwareStagingErrorCode.ContextMismatch,
                phase);
            RootIdentitySnapshot sourceScope = sourceDirectoryGuard.Snapshot;
            RootIdentitySnapshot workParent = workParentGuard.Snapshot;
            bool overlapsBeforeMint =
                freshSource.SourceKind == SoftwarePackageSourceKind.Directory
                    ? Overlaps(sourceScope, workParent)
                    : IsWithin(workParent, sourceScope);
            if (overlapsBeforeMint)
                throw Failure(SoftwareStagingErrorCode.SourceOverlap, phase);

            phase = SoftwareStagingPhase.AcquireOperation;
            operation = await operations.CreateOwnedWorkRootAsync(
                ManagedWorkRootPurpose.TemporaryWork, cancellationToken)
                .ConfigureAwait(false);
            if (operation.OperationId == Guid.Empty
                || operation.Purpose != ManagedWorkRootPurpose.TemporaryWork)
                throw Failure(SoftwareStagingErrorCode.ContextMismatch, phase);

            phase = SoftwareStagingPhase.ValidateOperation;
            RootIdentitySnapshot liveRoot = operation.Root;
            operationRootPath = liveRoot.CanonicalPath;
            if (!liveRoot.AncestryVerified
                || !Path.IsPathFullyQualified(liveRoot.CanonicalPath)
                || liveRoot.AncestorIdentities.Count == 0
                || liveRoot.AncestorIdentities[0]
                    != workParent.Identity
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetDirectoryName(liveRoot.CanonicalPath),
                    workParent.CanonicalPath)
                || !StringComparer.Ordinal.Equals(
                    Path.GetFileName(liveRoot.CanonicalPath),
                    ".tracefold-work-" + operation.OperationId.ToString("N")))
                throw Failure(SoftwareStagingErrorCode.ContextMismatch, phase);
            ControlledReparseGuard.RejectPath(
                workParentPath, liveRoot.CanonicalPath, includeCandidate: true);
            SoftwareDirectoryGuard rootGuard = ProbeDirectory(liveRoot.CanonicalPath,
                SoftwareStagingErrorCode.ContextMismatch, phase);
            SoftwareDirectoryGuard stagedSourceGuard =
                sourceDirectoryGuard
                ?? throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                    phase);
            SoftwareDirectoryGuard stagedWorkParentGuard =
                workParentGuard
                ?? throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                    phase);
            staged = new SoftwareStagedPackage(operation, liveRoot, rootGuard,
                stagedSourceGuard, stagedWorkParentGuard, _inspector, _probe,
                DeleteFaultForFixture);
            sourceDirectoryGuard = null;
            workParentGuard = null;

            RootIdentitySnapshot sourceScopeAfterMint = sourceScope;
            bool overlapsAfterMint =
                freshSource.SourceKind == SoftwarePackageSourceKind.Directory
                    ? Overlaps(sourceScopeAfterMint, liveRoot)
                    : IsWithin(liveRoot, sourceScopeAfterMint);
            if (overlapsAfterMint)
                throw Failure(SoftwareStagingErrorCode.SourceOverlap, phase);
            if (staged.HasEntriesBelowRoot())
                throw Failure(SoftwareStagingErrorCode.DestinationBusy, phase);

            phase = SoftwareStagingPhase.CreatePayload;
            staged.CreatePayloadDirectory(cancellationToken);
            payloadPath = staged.PayloadPath;
            if (beforeCopyAsync is not null)
            {
                phase = SoftwareStagingPhase.AssociateStaging;
                var association = new SoftwareStagingAssociation(
                    staged.OperationId, staged.OperationRoot, staged.PayloadIdentity,
                    staged.PayloadPath, expected.Source, expected);
                beforeCopyAttempted = true;
                await beforeCopyAsync(association, staged, cancellationToken)
                    .ConfigureAwait(false);
                beforeCopyCompleted = true;
                phase = SoftwareStagingPhase.CreatePayload;
            }
            staged.CreateDirectories(expected, cancellationToken);

            phase = SoftwareStagingPhase.CopyFiles;
            if (freshSource.SourceKind == SoftwarePackageSourceKind.ZipArchive)
            {
                await StageZipAsync(staged, freshSource, expected, limits,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await StageDirectoryAsync(staged, freshSource, expected,
                    cancellationToken).ConfigureAwait(false);
            }

            phase = SoftwareStagingPhase.VerifyTarget;
            if (!staged.HasOnlyKnownPayloadChild())
                throw Failure(SoftwareStagingErrorCode.DestinationBusy, phase);
            await staged.VerifyCompleteTargetAsync(expected, limits,
                cancellationToken).ConfigureAwait(false);
            phase = SoftwareStagingPhase.ReobserveSource;
            SoftwarePackagePreview finalSource = await InspectSourceAsync(
                freshSource, limits, cancellationToken).ConfigureAwait(false);
            RequireSourceIdentity(freshSource, finalSource);
            if (!staged.HasOnlyKnownPayloadChild())
                throw Failure(SoftwareStagingErrorCode.DestinationBusy,
                    SoftwareStagingPhase.VerifyTarget);
            await staged.VerifyCompleteTargetAsync(expected, limits,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            phase = SoftwareStagingPhase.Cleanup;
            staged.CloseTransientGuards();
            if (!staged.HasOnlyKnownPayloadChild())
                throw Failure(SoftwareStagingErrorCode.DestinationBusy,
                    SoftwareStagingPhase.VerifyTarget);
            staged.MarkReady();
            phase = SoftwareStagingPhase.Ready;
            SoftwareStagedPackage result = staged
                ?? throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                    SoftwareStagingPhase.Ready);
            staged = null;
            return result;
        }
        catch (Exception primary)
        {
            if (retainOnBeforeCopyFailure && beforeCopyAttempted
                && !beforeCopyCompleted && staged is not null)
            {
                throw new SoftwareStagingException(
                    ErrorCode(primary), phase, primary,
                    operation?.OperationId, operationRootPath, payloadPath,
                    staged.KnownOwnedPaths,
                    childrenCleaned: false, operationReleased: false,
                    retainedOperation: staged);
            }
            var cleanup = new List<Exception>();
            if (primary.Data[CloseFailureDataKey]
                is IEnumerable<Exception> attachedCloseFailures)
                cleanup.AddRange(attachedCloseFailures);
            var retainedGuards = new List<SoftwareDirectoryGuard>();
            CloseGuard(sourceDirectoryGuard, cleanup, retainedGuards);
            sourceDirectoryGuard = null;
            CloseGuard(workParentGuard, cleanup, retainedGuards);
            workParentGuard = null;
            bool? childrenCleaned = null;
            bool? operationReleased = null;
            IAsyncDisposable? retained = null;
            if (staged is not null)
            {
                staged.AttachTransientGuards(retainedGuards);
                await staged.CloseAfterFailureAsync(cleanup).ConfigureAwait(false);
                childrenCleaned = staged.ChildrenCleaned;
                operationReleased = staged.OperationReleased;
                retained = staged.OperationReleased == false ? staged.RetainOperation() : null;
            }
            else if (operation is not null)
            {
                if (retainedGuards.Count != 0)
                {
                    operationReleased = null;
                    retained = new SoftwareRetainedResources(
                        retainedGuards, operation);
                }
                else
                {
                    try
                    {
                        await operation.DisposeAsync().ConfigureAwait(false);
                        operationReleased = true;
                    }
                    catch (Exception failure)
                    {
                        cleanup.Add(failure);
                        operationReleased = null;
                        retained = operation;
                    }
                }
            }
            else if (retainedGuards.Count != 0)
            {
                retained = new SoftwareRetainedResources(retainedGuards, null);
            }

            if (primary is OperationCanceledException && cleanup.Count == 0)
                throw;
            throw new SoftwareStagingException(
                ErrorCode(primary),
                phase,
                primary,
                operation?.OperationId,
                operationRootPath,
                payloadPath,
                staged?.KnownOwnedPaths,
                cleanup,
                childrenCleaned,
                operationReleased,
                retained);
        }
    }

    private async Task<SoftwarePackagePreview> InspectSourceAsync(
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        CancellationToken cancellationToken) =>
        await _inspector.InspectAsync(
            new SoftwarePreviewRequest(source.SourceFullPath, source.SourceKind)
            {
                Limits = limits
            },
            cancellationToken).ConfigureAwait(false);

    private SoftwareDirectoryGuard ProbeSourceDirectory(
        SoftwarePackagePreview source, SoftwareStagingPhase phase)
    {
        string path = source.SourceKind == SoftwarePackageSourceKind.Directory
            ? source.SourceFullPath
            : Path.GetDirectoryName(source.SourceFullPath)
                ?? throw Failure(SoftwareStagingErrorCode.SourceChanged, phase);
        return ProbeDirectory(path, SoftwareStagingErrorCode.SourceChanged,
            phase);
    }

    private static void RequireSourceIdentity(
        SoftwarePackagePreview expected, SoftwarePackagePreview actual)
    {
        if (expected.SourceKind != actual.SourceKind
            || !StringComparer.OrdinalIgnoreCase.Equals(
                expected.SourceFullPath, actual.SourceFullPath)
            || expected.SourceLength != actual.SourceLength
            || !StringComparer.Ordinal.Equals(
                expected.SourceSha256, actual.SourceSha256)
            || !StringComparer.Ordinal.Equals(
                expected.InventorySha256, actual.InventorySha256)
            || expected.TotalFileBytes != actual.TotalFileBytes
            || expected.TotalCompressedBytes != actual.TotalCompressedBytes
            || expected.Entries.Count != actual.Entries.Count)
            throw Failure(SoftwareStagingErrorCode.SourceChanged,
                SoftwareStagingPhase.ValidateSource);
        for (int index = 0; index < expected.Entries.Count; index++)
        {
            SoftwarePackageEntry left = expected.Entries[index];
            SoftwarePackageEntry right = actual.Entries[index];
            if (left.Kind != right.Kind
                || !StringComparer.Ordinal.Equals(
                    left.RelativePath, right.RelativePath)
                || left.Length != right.Length
                || !StringComparer.Ordinal.Equals(left.Sha256, right.Sha256))
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.ValidateSource);
        }
    }

    private static void CloseGuard(
        SoftwareDirectoryGuard? guard, List<Exception> failures,
        List<SoftwareDirectoryGuard> retained)
    {
        if (guard is null) return;
        try { guard.Close(); }
        catch (Exception failure)
        {
            failures.Add(failure);
            retained.Add(guard);
        }
    }

    private async Task StageDirectoryAsync(
        SoftwareStagedPackage staged,
        SoftwarePackagePreview source,
        SoftwareTargetPayload expected,
        CancellationToken cancellationToken)
    {
        string sourceRoot = source.SourceFullPath;
        foreach (SoftwareTargetPayloadEntry file in expected.Entries
                     .Where(item => item.Kind == SoftwareEntryKind.File))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string inputPath = ResolveSourcePath(
                sourceRoot, file.RelativePath, cancellationToken);
            string outputPath = staged.Child(file.RelativePath);
            ControlledReparseGuard.RejectPath(sourceRoot, inputPath,
                includeCandidate: true);
            ControlledReparseGuard.RejectPath(
                staged.OperationRoot.CanonicalPath, outputPath,
                includeCandidate: true);
            await CopyDirectoryFileAsync(staged, inputPath, outputPath, file,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CopyDirectoryFileAsync(
        SoftwareStagedPackage staged,
        string inputPath,
        string outputPath,
        SoftwareTargetPayloadEntry file,
        CancellationToken cancellationToken)
    {
        SoftwarePendingClose? inputClose = null;
        SoftwarePendingClose? outputClose = null;
        Exception? primary = null;
        var closeFailures = new List<Exception>();
        try
        {
            FileStream inputStream = new(inputPath, FileMode.Open, FileAccess.Read,
                FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            inputClose = CreatePendingClose(
                "software.stage.source-input", inputStream.DisposeAsync,
                () => inputStream.SafeFileHandle.IsClosed);
            staged.TrackPendingClose(inputClose);
            if (inputStream.Length != file.Length)
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
            FileStream outputStream = staged.CreateOutputFile(
                outputPath, file.Length, file.Sha256);
            outputClose = CreatePendingClose(
                "software.stage.target-output", outputStream.DisposeAsync,
                () => outputStream.SafeFileHandle.IsClosed);
            staged.TrackPendingClose(outputClose);
            if (CopyFaultForFixture?.Invoke(file.RelativePath)
                is Exception copyFault)
                throw copyFault;
            (long length, string sha, _) = await CopyHashedAsync(
                inputStream, outputStream, file.Length, expectedCrc: null,
                cancellationToken).ConfigureAwait(false);
            if (length != file.Length
                || !StringComparer.Ordinal.Equals(sha, file.Sha256))
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
        }
        catch (Exception failure)
        {
            primary = failure;
        }
        finally
        {
            await ClosePendingAsync(staged, outputClose, closeFailures)
                .ConfigureAwait(false);
            await ClosePendingAsync(staged, inputClose, closeFailures)
                .ConfigureAwait(false);
        }
        ThrowBodyAndCloseFailures(primary, closeFailures);
    }

    private SoftwarePendingClose CreatePendingClose(
        string label, Func<ValueTask> close, Func<bool>? isClosed = null) =>
        PendingCloseFactoryForFixture?.Invoke(label, close, isClosed)
        ?? new(label, close, null, isClosed);

    private static async Task ClosePendingAsync(
        SoftwareStagedPackage staged, SoftwarePendingClose? close,
        List<Exception> failures)
    {
        if (close is null) return;
        try
        {
            await close.CloseAsync().ConfigureAwait(false);
            staged.ForgetPendingClose(close);
        }
        catch (Exception failure) { failures.Add(failure); }
    }

    private static void ThrowBodyAndCloseFailures(
        Exception? primary, IReadOnlyList<Exception> closeFailures)
    {
        if (primary is null && closeFailures.Count == 0) return;
        if (primary is null)
        {
            var closeOnly = new SoftwareStagingException(
                SoftwareStagingErrorCode.CleanupFailed,
                SoftwareStagingPhase.CopyFiles,
                closeFailures[0],
                cleanupFailures: closeFailures.Skip(1));
            closeOnly.Data[CloseFailureDataKey] = closeFailures.ToArray();
            throw closeOnly;
        }
        if (closeFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        IEnumerable<Exception> prior =
            primary.Data[CloseFailureDataKey] is IEnumerable<Exception> existing
                ? existing
                : Array.Empty<Exception>();
        primary.Data[CloseFailureDataKey] =
            prior.Concat(closeFailures).ToArray();
        ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private async Task StageZipAsync(
        SoftwareStagedPackage staged,
        SoftwarePackagePreview source,
        SoftwareTargetPayload expected,
        SoftwarePreviewLimits limits,
        CancellationToken cancellationToken)
    {
        if (source.SourceLength is not long sourceLength
            || source.SourceSha256 is null)
            throw Failure(SoftwareStagingErrorCode.SourceChanged,
                SoftwareStagingPhase.CopyFiles);
        ControlledReparseGuard.RejectPath(source.SourceFullPath,
            source.SourceFullPath, includeCandidate: true);
        SoftwarePendingClose? inputClose = null;
        ZipArchive? archive = null;
        SoftwarePendingClose? archiveClose = null;
        Exception? primary = null;
        var closeFailures = new List<Exception>();
        try
        {
            FileStream inputStream = new(source.SourceFullPath, FileMode.Open,
                FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.RandomAccess);
            inputClose = CreatePendingClose(
                "software.stage.zip-input", inputStream.DisposeAsync,
                () => inputStream.SafeFileHandle.IsClosed);
            staged.TrackPendingClose(inputClose);
            if (inputStream.Length != sourceLength)
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
            inputStream.Position = 0;
            string beforeSha = Convert.ToHexString(
                await SHA256.HashDataAsync(inputStream, cancellationToken)
                    .ConfigureAwait(false));
            if (!StringComparer.Ordinal.Equals(beforeSha, source.SourceSha256))
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);

            IReadOnlyList<CbzZipMember> members =
                await SoftwareZipPreflightAdapter.ReadAsync(inputStream, limits,
                    cancellationToken).ConfigureAwait(false);
            Dictionary<string, CbzZipMember> membersByCollision =
                members.ToDictionary(
                    member => CollisionKey(NormalizeZipMemberPath(member.Name)),
                    StringComparer.Ordinal);
            Dictionary<string, SoftwarePackageEntry> sourceByCollision =
                source.Entries.ToDictionary(
                    entry => CollisionKey(entry.RelativePath),
                    StringComparer.OrdinalIgnoreCase);
            if (membersByCollision.Count != source.Entries.Count)
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
            foreach (SoftwarePackageEntry sourceEntry in source.Entries)
            {
                if (!membersByCollision.TryGetValue(
                        CollisionKey(sourceEntry.RelativePath),
                        out CbzZipMember? member)
                    || (sourceEntry.Kind == SoftwareEntryKind.Directory)
                        != member.Name.EndsWith('/')
                    || sourceEntry.Length != member.Length
                    || sourceEntry.ZipDosLastWrite != member.DosLastWrite
                    || sourceEntry.Kind == SoftwareEntryKind.File
                        && (sourceEntry.CompressedLength
                                != member.CompressedLength
                            || sourceEntry.Crc32 != member.Crc32))
                    throw Failure(SoftwareStagingErrorCode.SourceChanged,
                        SoftwareStagingPhase.CopyFiles);
            }
            inputStream.Position = 0;
            ZipArchive openedArchive = new(inputStream, ZipArchiveMode.Read,
                leaveOpen: true, new UTF8Encoding(false, true));
            archive = openedArchive;
            archiveClose = CreatePendingClose(
                "software.stage.zip-archive", () =>
                {
                    openedArchive.Dispose();
                    return ValueTask.CompletedTask;
                });
            staged.TrackPendingClose(archiveClose);
            if (archive.Entries.Count != source.Entries.Count)
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
            foreach (SoftwareTargetPayloadEntry file in expected.Entries
                         .Where(item => item.Kind == SoftwareEntryKind.File))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!membersByCollision.TryGetValue(
                        CollisionKey(file.RelativePath),
                        out CbzZipMember? member))
                    throw Failure(SoftwareStagingErrorCode.SourceChanged,
                        SoftwareStagingPhase.CopyFiles);
                ZipArchiveEntry entry = archive.GetEntry(member.Name)
                    ?? throw Failure(SoftwareStagingErrorCode.SourceChanged,
                        SoftwareStagingPhase.CopyFiles);
                SoftwarePackageEntry sourceEntry =
                    sourceByCollision[CollisionKey(file.RelativePath)];
                if (entry.Length != file.Length
                    || entry.Length != member.Length
                    || entry.CompressedLength != sourceEntry.CompressedLength
                    || entry.CompressedLength != member.CompressedLength
                    || sourceEntry.Crc32 is null
                    || sourceEntry.Crc32 != member.Crc32
                    || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000
                    || (entry.ExternalAttributes & 0x400) != 0)
                    throw Failure(SoftwareStagingErrorCode.SourceChanged,
                        SoftwareStagingPhase.CopyFiles);
                string outputPath = staged.Child(file.RelativePath);
                ControlledReparseGuard.RejectPath(
                    staged.OperationRoot.CanonicalPath, outputPath,
                    includeCandidate: true);
                await CopyZipEntryAsync(staged, entry, outputPath, file,
                    sourceEntry, cancellationToken).ConfigureAwait(false);
            }

            inputStream.Position = 0;
            string afterSha = Convert.ToHexString(
                await SHA256.HashDataAsync(inputStream, cancellationToken)
                    .ConfigureAwait(false));
            if (inputStream.Length != sourceLength
                || !StringComparer.Ordinal.Equals(afterSha, source.SourceSha256))
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
        }
        catch (Exception failure)
        {
            primary = failure;
        }
        finally
        {
            if (!staged.HasPendingClose("software.stage.zip-entry"))
            {
                await ClosePendingAsync(staged, archiveClose, closeFailures)
                    .ConfigureAwait(false);
                if (archiveClose is null || archiveClose.Closed)
                {
                    await ClosePendingAsync(staged, inputClose, closeFailures)
                        .ConfigureAwait(false);
                }
            }
        }
        ThrowBodyAndCloseFailures(primary, closeFailures);
    }

    private async Task CopyZipEntryAsync(
        SoftwareStagedPackage staged,
        ZipArchiveEntry entry,
        string outputPath,
        SoftwareTargetPayloadEntry file,
        SoftwarePackageEntry sourceEntry,
        CancellationToken cancellationToken)
    {
        SoftwarePendingClose? entryClose = null;
        SoftwarePendingClose? outputClose = null;
        Exception? primary = null;
        var closeFailures = new List<Exception>();
        try
        {
            Stream openedEntry = entry.Open();
            entryClose = CreatePendingClose(
                "software.stage.zip-entry", openedEntry.DisposeAsync);
            staged.TrackPendingClose(entryClose);
            FileStream outputStream = staged.CreateOutputFile(
                outputPath, file.Length, file.Sha256);
            outputClose = CreatePendingClose(
                "software.stage.target-output", outputStream.DisposeAsync,
                () => outputStream.SafeFileHandle.IsClosed);
            staged.TrackPendingClose(outputClose);
            if (CopyFaultForFixture?.Invoke(file.RelativePath)
                is Exception copyFault)
                throw copyFault;
            (long length, string sha, uint crc) = await CopyHashedAsync(
                openedEntry, outputStream, file.Length, sourceEntry.Crc32,
                cancellationToken).ConfigureAwait(false);
            if (length != file.Length
                || !StringComparer.Ordinal.Equals(sha, file.Sha256)
                || crc != sourceEntry.Crc32)
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
        }
        catch (Exception failure)
        {
            primary = failure;
        }
        finally
        {
            await ClosePendingAsync(staged, outputClose, closeFailures)
                .ConfigureAwait(false);
            await ClosePendingAsync(staged, entryClose, closeFailures)
                .ConfigureAwait(false);
        }
        ThrowBodyAndCloseFailures(primary, closeFailures);
    }

    private static async Task<(long Length, string Sha256, uint Crc32)>
        CopyHashedAsync(
            Stream input,
            Stream output,
            long expectedLength,
            uint? expectedCrc,
            CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        uint crc = uint.MaxValue;
        long total = 0;
        try
        {
            while (true)
            {
                long remaining = expectedLength - total;
                int request = remaining >= buffer.Length
                    ? buffer.Length
                    : checked((int)remaining + 1);
                int read = await input.ReadAsync(
                    buffer.AsMemory(0, request), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0) break;
                total = checked(total + read);
                if (total > expectedLength)
                    throw Failure(SoftwareStagingErrorCode.SourceChanged,
                        SoftwareStagingPhase.CopyFiles);
                hash.AppendData(buffer, 0, read);
                for (int index = 0; index < read; index++)
                    crc = Crc32Table[(crc ^ buffer[index]) & 0xff] ^ (crc >> 8);
                await output.WriteAsync(buffer.AsMemory(0, read),
                    cancellationToken).ConfigureAwait(false);
            }
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            uint actualCrc = ~crc;
            if (expectedCrc is uint required && actualCrc != required)
                throw Failure(SoftwareStagingErrorCode.CopyFailed,
                    SoftwareStagingPhase.CopyFiles);
            return (total, Convert.ToHexString(hash.GetHashAndReset()),
                actualCrc);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    internal static string Child(string root, string relativePath) =>
        ControlledPathGuard.RequireDescendant(
            root,
            Path.Combine(root, relativePath.Replace(
                '/', Path.DirectorySeparatorChar)));

    private static string ResolveSourcePath(
        string root, string normalizedRelativePath,
        CancellationToken cancellationToken)
    {
        string current = root;
        foreach (string segment in normalizedRelativePath.Split('/'))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] matches = Directory.EnumerateFileSystemEntries(
                    current, "*", SourceEnumeration)
                .Where(path => StringComparer.Ordinal.Equals(
                    Path.GetFileName(path), segment))
                .ToArray();
            if (matches.Length != 1)
                throw Failure(SoftwareStagingErrorCode.SourceChanged,
                    SoftwareStagingPhase.CopyFiles);
            current = matches[0];
            ControlledReparseGuard.RejectPath(root, current,
                includeCandidate: true);
        }
        return ControlledPathGuard.RequireDescendant(root, current);
    }

    private static string NormalizeZipMemberPath(string name)
    {
        string path = name.EndsWith('/') ? name[..^1] : name;
        return path.Normalize(NormalizationForm.FormC);
    }

    private static string CollisionKey(string path) =>
        path.Normalize(NormalizationForm.FormC);

    private SoftwareDirectoryGuard ProbeDirectory(
        string path, string code, SoftwareStagingPhase phase)
    {
        RootIdentityProbeResult result = _probe.Probe(path);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is not { Snapshot.AncestryVerified: true })
        {
            Exception? error = result.Error;
            result.Dispose();
            throw Failure(code, phase, error);
        }
        return new SoftwareDirectoryGuard(result);
    }

    private static bool Overlaps(
        RootIdentitySnapshot first, RootIdentitySnapshot second) =>
        first.Identity == second.Identity
        || first.AncestorIdentities.Contains(second.Identity)
        || second.AncestorIdentities.Contains(first.Identity);

    private static bool IsWithin(
        RootIdentitySnapshot ancestor, RootIdentitySnapshot candidate) =>
        candidate.Identity == ancestor.Identity
        || candidate.AncestorIdentities.Contains(ancestor.Identity);

    private static SoftwareStagingException Failure(
        string code, SoftwareStagingPhase phase, Exception? inner = null) =>
        new(code, phase, inner);

    private static string ErrorCode(Exception primary) => primary switch
    {
        SoftwareStagingException staged => staged.Code,
        OperationCanceledException => SoftwareStagingErrorCode.CopyFailed,
        SoftwarePreviewException preview when preview.Code
            == SoftwarePreviewErrorCode.SourceChanged =>
            SoftwareStagingErrorCode.SourceChanged,
        SoftwarePreviewException => SoftwareStagingErrorCode.CopyFailed,
        _ => SoftwareStagingErrorCode.CopyFailed
    };

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (int index = 0; index < table.Length; index++)
        {
            uint value = (uint)index;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) == 0 ? value >> 1 : 0xedb88320U ^ (value >> 1);
            table[index] = value;
        }
        return table;
    }
}
