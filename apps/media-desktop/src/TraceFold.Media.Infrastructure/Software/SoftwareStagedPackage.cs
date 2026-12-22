using System.Security.Cryptography;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Software;

internal sealed class SoftwareStagedPackage : ISoftwareStagedPackage,
    ISoftwarePublicationCloseAcknowledgement
{
    private static readonly EnumerationOptions RootEnumeration = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = 0
    };
    private readonly IManagedSpaceOperation _operation;
    private readonly RootIdentitySnapshot _operationRoot;
    private readonly SoftwareDirectoryGuard _rootGuard;
    private readonly List<SoftwareDirectoryGuard> _transientGuards;
    private readonly ISoftwarePackageInspector _inspector;
    private readonly IRootIdentityProbe _probe;
    private readonly Func<string, Exception?>? _deleteFaultForFixture;
    private readonly List<OwnedDirectory> _directories = [];
    private readonly List<OwnedFile> _files = [];
    private readonly List<SoftwarePendingClose> _pendingCloses = [];
    private readonly SemaphoreSlim _close = new(1, 1);
    private SoftwareDirectoryGuard? _payloadGuard;
    private RootIdentity? _payloadIdentity;
    private string? _payloadPath;
    private SoftwarePreviewLimits? _limits;
    private SoftwareTargetPayload? _payload;
    private bool _ready;
    private bool _released;
    private bool _childrenCleaned;
    private bool _closeAttempted;
    private bool _cleanupStarted;
    private bool _operationReleased;
    private bool _operationReleaseUnknown;
    private bool _operationBorrowed;
    private bool _moveGuardsReleased;
    private bool _publicationMoveUncertain;
    private bool _publicationCommitted;

    internal SoftwareStagedPackage(
        IManagedSpaceOperation operation,
        RootIdentitySnapshot operationRoot,
        SoftwareDirectoryGuard rootGuard,
        SoftwareDirectoryGuard sourceGuard,
        SoftwareDirectoryGuard workParentGuard,
        ISoftwarePackageInspector inspector,
        IRootIdentityProbe probe,
        Func<string, Exception?>? deleteFaultForFixture)
    {
        _operation = operation;
        _operationRoot = operationRoot;
        _rootGuard = rootGuard;
        _transientGuards = [sourceGuard, workParentGuard];
        _inspector = inspector;
        _probe = probe;
        _deleteFaultForFixture = deleteFaultForFixture;
    }

    public Guid OperationId => _operation.OperationId;
    public RootIdentitySnapshot OperationRoot
    {
        get
        {
            RequireActive();
            return RequireLiveOperationRoot();
        }
    }
    public RootIdentity PayloadIdentity
    {
        get
        {
            RequireActive();
            RequireLiveOperationRoot();
            if (_payloadIdentity is null
                || _payloadGuard is null
                || _payloadGuard.Snapshot.Identity != _payloadIdentity)
                throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                    SoftwareStagingPhase.ValidateOperation);
            return _payloadIdentity;
        }
    }
    public string PayloadPath =>
        _payloadPath ?? throw new ObjectDisposedException(nameof(SoftwareStagedPackage));
    public SoftwareTargetPayload Payload =>
        _payload ?? throw new InvalidOperationException("software.staging.not_ready");
    public IReadOnlyList<string> KnownOwnedPaths => Array.AsReadOnly(
        _directories.Select(item => item.Path)
            .Concat(_files.Select(item => item.Path))
            .ToArray());
    public bool ChildrenCleaned => _childrenCleaned;
    public bool OperationReleased => _operationReleased;
    bool ISoftwarePublicationCloseAcknowledgement.SoftwarePublicationCloseConfirmed =>
        _released;

    internal bool HasEntriesBelowRoot() =>
        Directory.EnumerateFileSystemEntries(
            _operationRoot.CanonicalPath, "*", RootEnumeration)
            .Any();

    internal bool HasOnlyKnownPayloadChild()
    {
        string[] entries = Directory.EnumerateFileSystemEntries(
            _operationRoot.CanonicalPath, "*", RootEnumeration).ToArray();
        return _payloadPath is null
            ? entries.Length == 0
            : entries.Length == 1
                && StringComparer.OrdinalIgnoreCase.Equals(entries[0], _payloadPath);
    }

    internal void CreatePayloadDirectory(CancellationToken cancellationToken)
    {
        RequireActive();
        cancellationToken.ThrowIfCancellationRequested();
        if (_payloadPath is not null)
            throw new InvalidOperationException("software.staging.payload_exists");
        string path = SoftwarePackageStager.Child(
            _operationRoot.CanonicalPath, SoftwarePackageStager.PayloadDirectoryName);
        OwnedDirectory payload = CreateDirectory(
            _operationRoot.CanonicalPath, path, retainGuard: true,
            out SoftwareDirectoryGuard? retainedGuard);
        _payloadPath = path;
        _payloadIdentity = payload.Identity;
        SoftwareDirectoryGuard guard = retainedGuard
            ?? throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                SoftwareStagingPhase.CreatePayload);
        RootIdentitySnapshot snapshot = guard.Snapshot;
        if (snapshot.Identity != payload.Identity
            || !snapshot.AncestorIdentities.Contains(
                _operationRoot.Identity))
        {
            _transientGuards.Add(guard);
            guard.Close();
            throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                SoftwareStagingPhase.CreatePayload);
        }
        _payloadGuard = guard;
        _payloadIdentity = snapshot.Identity;
        _payloadPath = snapshot.CanonicalPath;
    }

    internal void CreateDirectories(
        SoftwareTargetPayload payload, CancellationToken cancellationToken)
    {
        RequireActive();
        foreach (SoftwareTargetPayloadEntry directory in payload.Entries
                     .Where(item => item.Kind == SoftwareEntryKind.Directory)
                     .OrderBy(item => item.RelativePath.Count(character =>
                         character == '/'))
                     .ThenBy(item => item.RelativePath, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            CreateDirectory(PayloadPath, Child(directory.RelativePath),
                retainGuard: false, out _);
        }
    }

    internal string Child(string relativePath)
    {
        RequireActive();
        if (_payloadPath is null)
            throw new InvalidOperationException("software.staging.payload_missing");
        return SoftwarePackageStager.Child(_payloadPath, relativePath);
    }

    internal FileStream CreateOutputFile(
        string path, long expectedLength, string? expectedSha256)
    {
        RequireActive();
        _ = ControlledPathGuard.RequireDescendant(PayloadPath, path);
        if (expectedSha256 is null)
            throw Failure(SoftwareStagingErrorCode.InvalidRequest,
                SoftwareStagingPhase.CopyFiles);
        var file = new OwnedFile(path, expectedLength, expectedSha256);
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 81920, FileOptions.Asynchronous
                | FileOptions.SequentialScan);
        try
        {
            file.Identity = Win32RootIdentityResolver.ReadExactRegularFileIdentity(
                output, path);
            _files.Add(file);
            return output;
        }
        catch
        {
            if (!_files.Contains(file)) _files.Add(file);
            output.Dispose();
            throw;
        }
    }

    internal async Task VerifyCompleteTargetAsync(
        SoftwareTargetPayload payload,
        SoftwarePreviewLimits limits,
        CancellationToken cancellationToken)
    {
        RequireActive();
        RequireLiveOperationRoot();
        SoftwarePackagePreview target = await _inspector.InspectAsync(
            new SoftwarePreviewRequest(PayloadPath,
                SoftwarePackageSourceKind.Directory)
            {
                Limits = limits
            },
            cancellationToken).ConfigureAwait(false);
        if (!payload.MatchesCompleteDirectory(target))
            throw Failure(SoftwareStagingErrorCode.TargetMismatch,
                SoftwareStagingPhase.VerifyTarget);
        _payload = payload;
        _limits = limits;
    }

    internal void MarkReady()
    {
        RequireActive();
        if (_payload is null || _limits is null)
            throw new InvalidOperationException("software.staging.not_verified");
        _ready = true;
    }

    internal IAsyncDisposable RetainOperation() => this;

    internal async ValueTask<TResult> RunWithOperationAsync<TResult>(
        Func<IManagedSpaceOperation, CancellationToken, ValueTask<TResult>> use,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(use);
        await _close.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireActive();
            if (_closeAttempted)
                throw new ObjectDisposedException(nameof(ISoftwareStagedPackage));
            if (!_ready)
                throw new InvalidOperationException("software.staging.not_ready");
            if (_operationBorrowed)
                throw new InvalidOperationException("software.staging.operation_borrowed");
            RequireLiveOperationRoot();
            cancellationToken.ThrowIfCancellationRequested();
            _operationBorrowed = true;
            return await use(_operation, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _close.Release();
        }
    }

    internal void TrackPendingClose(SoftwarePendingClose close)
    {
        ArgumentNullException.ThrowIfNull(close);
        _pendingCloses.Add(close);
    }

    internal void ForgetPendingClose(SoftwarePendingClose close) =>
        _pendingCloses.Remove(close);

    internal bool HasPendingClose(string label) =>
        _pendingCloses.Any(close => StringComparer.Ordinal.Equals(
            close.Label, label));

    internal RootIdentity PreparePayloadForMove()
    {
        RequireActive();
        if (_publicationMoveUncertain || _publicationCommitted
            || _moveGuardsReleased || _payloadGuard is null
            || _payloadIdentity is null)
            throw new InvalidOperationException(
                "software.staging.publication_move_state");
        _closeAttempted = true;
        RootIdentity identity = _payloadIdentity;
        _payloadGuard.Close();
        _payloadGuard = null;
        _moveGuardsReleased = true;
        return identity;
    }

    internal void MarkPublicationMoveUncertain()
    {
        if (!_moveGuardsReleased || _publicationCommitted)
            throw new InvalidOperationException(
                "software.staging.publication_move_state");
        _publicationMoveUncertain = true;
        _ready = false;
    }

    internal void MarkPublicationCommitted()
    {
        if (!_moveGuardsReleased || _publicationCommitted)
            throw new InvalidOperationException(
                "software.staging.publication_move_state");
        _publicationMoveUncertain = false;
        _publicationCommitted = true;
        _ready = false;
        _payloadGuard = null;
        _payloadPath = null;
        _payloadIdentity = null;
        _directories.Clear();
        _files.Clear();
    }

    internal async Task VerifyPublicationTargetAsync(
        RootIdentitySnapshot target, CancellationToken cancellationToken)
    {
        RequireActive();
        if (!_moveGuardsReleased || _publicationCommitted
            || _publicationMoveUncertain || _payloadIdentity is null
            || _payload is null || _limits is null
            || target.Identity != _payloadIdentity)
            throw Failure(SoftwareStagingErrorCode.TargetMismatch,
                SoftwareStagingPhase.VerifyTarget);
        SoftwarePackagePreview observed = await _inspector.InspectAsync(
            new SoftwarePreviewRequest(target.CanonicalPath,
                SoftwarePackageSourceKind.Directory)
            {
                Limits = _limits
            },
            cancellationToken).ConfigureAwait(false);
        if (!_payload.MatchesCompleteDirectory(observed))
            throw Failure(SoftwareStagingErrorCode.TargetMismatch,
                SoftwareStagingPhase.VerifyTarget);
    }

    internal void AttachTransientGuards(
        IEnumerable<SoftwareDirectoryGuard> guards)
    {
        foreach (SoftwareDirectoryGuard guard in guards)
        {
            if (!_transientGuards.Contains(guard))
                _transientGuards.Add(guard);
        }
    }

    internal void CloseTransientGuards()
    {
        var failures = new List<Exception>();
        foreach (SoftwareDirectoryGuard guard in _transientGuards)
        {
            try { guard.Close(); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count != 0)
            throw Failure(SoftwareStagingErrorCode.CleanupFailed,
                SoftwareStagingPhase.Cleanup,
                new AggregateException(
                    "software.staging.transient_guard_close_failed", failures));
    }

    internal async Task CloseAfterFailureAsync(List<Exception> failures)
    {
        await _close.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _closeAttempted = true;
            if (!_released)
            {
                var attemptFailures = new List<Exception>();
                await CloseCoreAsync(verifyComplete: false, attemptFailures)
                    .ConfigureAwait(false);
                failures.AddRange(attemptFailures);
            }
        }
        finally
        {
            _close.Release();
        }
    }

    public void Dispose() =>
        DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        await _close.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_released) return;
            _closeAttempted = true;
            var failures = new List<Exception>();
            await CloseCoreAsync(verifyComplete: _ready, failures)
                .ConfigureAwait(false);
            if (failures.Count != 0)
                throw new SoftwareStagingException(
                    SoftwareStagingErrorCode.CleanupFailed,
                    SoftwareStagingPhase.Cleanup,
                    failures[0],
                    OperationId,
                    _operationRoot.CanonicalPath,
                    _payloadPath,
                    KnownOwnedPaths,
                    failures.Skip(1),
                    _childrenCleaned,
                    _operationReleaseUnknown ? null : _operationReleased,
                    _operationReleased ? null : this);
        }
        finally
        {
            _close.Release();
        }
    }

    private async Task CloseCoreAsync(
        bool verifyComplete, List<Exception> failures)
    {
        if (_publicationMoveUncertain)
        {
            failures.Add(Failure(SoftwareStagingErrorCode.PublicationMoveUncertain,
                SoftwareStagingPhase.Cleanup));
            return;
        }
        if (!_childrenCleaned)
        {
            await ClosePendingClosesAsync(failures).ConfigureAwait(false);
            if (failures.Count != 0) return;
            foreach (SoftwareDirectoryGuard guard in _transientGuards)
            {
                try { guard.Close(); }
                catch (Exception failure) { failures.Add(failure); }
            }
            if (failures.Count != 0) return;
            try
            {
                if (!HasOnlyKnownPayloadChild())
                {
                    failures.Add(Failure(SoftwareStagingErrorCode.DestinationBusy,
                        SoftwareStagingPhase.Cleanup));
                    return;
                }
            }
            catch (Exception failure)
            {
                failures.Add(failure);
                return;
            }
            bool contentVerified = true;
            if (verifyComplete && !_cleanupStarted)
            {
                try
                {
                    string? payloadPath = _payloadPath;
                    if (_payload is null || _limits is null || payloadPath is null)
                        throw Failure(SoftwareStagingErrorCode.TargetMismatch,
                            SoftwareStagingPhase.Cleanup);
                    SoftwarePackagePreview target = await _inspector.InspectAsync(
                        new SoftwarePreviewRequest(payloadPath,
                            SoftwarePackageSourceKind.Directory)
                        {
                            Limits = _limits
                        },
                        CancellationToken.None).ConfigureAwait(false);
                    contentVerified = _payload.MatchesCompleteDirectory(target);
                    if (!contentVerified)
                        throw Failure(SoftwareStagingErrorCode.TargetMismatch,
                            SoftwareStagingPhase.Cleanup);
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                    contentVerified = false;
                }
            }

            try { ValidateKnownTargetMembership(failures); }
            catch (Exception failure) { failures.Add(failure); }
            if (failures.Count != 0) return;
            if (contentVerified)
            {
                ValidateOwnedDirectories(failures);
                await ValidateOwnedFilesAsync(verifyComplete, failures)
                    .ConfigureAwait(false);
            }
            if (failures.Count == 0)
            {
                try
                {
                    _payloadGuard?.Dispose();
                    _payloadGuard = null;
                    _cleanupStarted = true;
                }
                catch (Exception failure) { failures.Add(failure); }
            }
            if (failures.Count == 0)
            {
                foreach (OwnedFile file in _files
                             .OrderByDescending(item => item.Path.Length))
                {
                    try
                    {
                        if (file.Deleted) continue;
                        if (!File.Exists(file.Path))
                            throw new IOException(
                                "software.staging.owned_file_missing");
                        if (_deleteFaultForFixture?.Invoke(file.Path)
                            is Exception fault)
                            throw fault;
                        File.Delete(file.Path);
                        file.Deleted = true;
                    }
                    catch (Exception failure)
                    {
                        failures.Add(failure);
                        break;
                    }
                }
                if (failures.Count == 0)
                {
                    foreach (OwnedDirectory directory in _directories
                                 .OrderByDescending(item => item.Path.Length))
                    {
                        try
                        {
                            if (directory.Deleted) continue;
                            if (!Directory.Exists(directory.Path))
                                throw new IOException(
                                    "software.staging.owned_directory_missing");
                            if (_deleteFaultForFixture?.Invoke(directory.Path)
                                is Exception fault)
                                throw fault;
                            Directory.Delete(directory.Path, recursive: false);
                            directory.Deleted = true;
                        }
                        catch (Exception failure)
                        {
                            failures.Add(failure);
                            break;
                        }
                    }
                }
            }
            _childrenCleaned = failures.Count == 0
                && _files.All(file => file.Deleted)
                && _directories.All(directory => directory.Deleted);
            if (failures.Count != 0) return;
        }
        else
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(
                        _operationRoot.CanonicalPath, "*",
                        RootEnumeration).Any())
                {
                    failures.Add(Failure(
                        SoftwareStagingErrorCode.DestinationBusy,
                        SoftwareStagingPhase.Cleanup));
                    return;
                }
            }
            catch (Exception failure)
            {
                failures.Add(failure);
                return;
            }
        }

        try
        {
            _rootGuard.Dispose();
        }
        catch (Exception failure)
        {
            failures.Add(failure);
            return;
        }
        try
        {
            await _operation.DisposeAsync().ConfigureAwait(false);
            _operationReleased = true;
            _operationReleaseUnknown = false;
        }
        catch (Exception failure)
        {
            _operationReleaseUnknown = true;
            failures.Add(failure);
            return;
        }
        _released = true;
    }

    private void ValidateOwnedDirectories(List<Exception> failures)
    {
        foreach (OwnedDirectory directory in _directories
                     .OrderBy(item => item.Path.Length))
        {
            if (directory.Deleted) continue;
            try
            {
                ControlledReparseGuard.RejectPath(
                    _operationRoot.CanonicalPath, directory.Path,
                    includeCandidate: true);
                SoftwareDirectoryGuard? actual = null;
                RootIdentity? observedIdentity =
                    _payloadGuard is not null
                    && _payloadPath is not null
                    && StringComparer.OrdinalIgnoreCase.Equals(
                        directory.Path, _payloadPath)
                        ? _payloadGuard.Snapshot.Identity
                        : null;
                if (observedIdentity is null)
                {
                    actual = ProbeDirectory(directory.Path);
                    observedIdentity = actual.Snapshot.Identity;
                }
                try
                {
                    if (directory.Identity is null
                        || observedIdentity != directory.Identity)
                        throw new IOException(
                            "software.staging.directory_identity_changed");
                }
                finally
                {
                    if (actual is not null)
                    {
                        try { actual.Close(); }
                        catch (Exception failure)
                        {
                            _transientGuards.Add(actual);
                            failures.Add(failure);
                        }
                    }
                }
            }
            catch (Exception failure) { failures.Add(failure); }
        }
    }

    private async Task ClosePendingClosesAsync(List<Exception> failures)
    {
        foreach (SoftwarePendingClose close in _pendingCloses
                     .OrderBy(static item => item.Label switch
                     {
                         "software.stage.target-output" => 0,
                         "software.stage.zip-entry" => 1,
                         "software.stage.zip-archive" => 2,
                         _ => 3
                     })
                     .ThenBy(static item => item.Label)
                     .ToArray())
        {
            try
            {
                await close.CloseAsync().ConfigureAwait(false);
                _pendingCloses.Remove(close);
            }
            catch (Exception failure)
            {
                failures.Add(failure);
                break;
            }
        }
    }

    private void ValidateKnownTargetMembership(List<Exception> failures)
    {
        string? payloadPath = _payloadPath;
        if (payloadPath is null) return;
        if (!Directory.Exists(payloadPath))
        {
            if (File.Exists(payloadPath)
                || !_directories.All(directory => directory.Deleted)
                || !_files.All(file => file.Deleted))
                failures.Add(new IOException(
                    "software.staging.owned_payload_missing"));
            return;
        }
        ControlledReparseGuard.RejectPath(
            _operationRoot.CanonicalPath, payloadPath,
            includeCandidate: true);

        Dictionary<string, OwnedFile> files = _files.ToDictionary(
            file => file.Path, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, OwnedDirectory> directories = _directories.ToDictionary(
            directory => directory.Path, StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(payloadPath);
        while (pending.TryPop(out string? directory))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(
                         directory, "*", RootEnumeration))
            {
                FileAttributes attributes = File.GetAttributes(path);
                bool isDirectory =
                    (attributes & FileAttributes.Directory) != 0;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    failures.Add(Failure(
                        SoftwareStagingErrorCode.CleanupFailed,
                        SoftwareStagingPhase.Cleanup));
                    continue;
                }
                if (files.TryGetValue(path, out OwnedFile? file))
                {
                    if (isDirectory || file.Deleted)
                        failures.Add(new IOException(
                            "software.staging.owned_file_changed"));
                    continue;
                }
                if (directories.TryGetValue(path, out OwnedDirectory? owned))
                {
                    if (!isDirectory || owned.Deleted)
                        failures.Add(new IOException(
                            "software.staging.owned_directory_changed"));
                    else
                        pending.Push(path);
                    continue;
                }
                failures.Add(new IOException(
                    "software.staging.unknown_target_member"));
            }
        }
    }

    private async Task ValidateOwnedFilesAsync(
        bool verifyContent, List<Exception> failures)
    {
        foreach (OwnedFile file in _files)
        {
            if (file.Deleted) continue;
            FileStream? input = null;
            try
            {
                ControlledReparseGuard.RejectPath(
                    _operationRoot.CanonicalPath, file.Path,
                    includeCandidate: true);
                input = new FileStream(file.Path, FileMode.Open,
                    FileAccess.Read, FileShare.Read, 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                RootIdentity actual =
                    Win32RootIdentityResolver.ReadExactRegularFileIdentity(
                        input, file.Path);
                if (file.Identity is null || actual != file.Identity)
                    throw new IOException("software.staging.file_identity_changed");
                if (verifyContent)
                {
                    if (input.Length != file.Length
                        || !StringComparer.Ordinal.Equals(
                            Convert.ToHexString(await SHA256.HashDataAsync(
                                input, CancellationToken.None)
                                .ConfigureAwait(false)),
                            file.Sha256))
                        throw new IOException("software.staging.file_content_changed");
                }
            }
            catch (Exception failure) { failures.Add(failure); }
            finally
            {
                if (input is not null)
                {
                    try { input.Dispose(); }
                    catch (Exception failure) { failures.Add(failure); }
                }
            }
        }
    }

    private OwnedDirectory CreateDirectory(
        string root, string path, bool retainGuard,
        out SoftwareDirectoryGuard? retainedGuard)
    {
        retainedGuard = null;
        RequireActive();
        _ = ControlledPathGuard.RequireDescendant(root, path);
        ControlledReparseGuard.RejectPath(root, path,
            includeCandidate: false);
        var created = new List<string>();
        if (!OwnedSpaceDirectory.TryCreate(path, created))
            throw Failure(SoftwareStagingErrorCode.DestinationBusy,
                SoftwareStagingPhase.CreatePayload);
        var directory = new OwnedDirectory(path);
        _directories.Add(directory);
        SoftwareDirectoryGuard guard = ProbeDirectory(path);
        try
        {
            RootIdentitySnapshot snapshot = guard.Snapshot;
            if (!snapshot.AncestorIdentities.Contains(
                    _operationRoot.Identity))
                throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                    SoftwareStagingPhase.CreatePayload);
            directory.Identity = snapshot.Identity;
            if (retainGuard)
            {
                retainedGuard = guard;
            }
            else
            {
                guard.Close();
            }
            return directory;
        }
        catch
        {
            if (!guard.Closed) _transientGuards.Add(guard);
            throw;
        }
    }

    private SoftwareDirectoryGuard ProbeDirectory(string path)
    {
        RootIdentityProbeResult result = _probe.Probe(path);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is not { Snapshot.AncestryVerified: true })
        {
            Exception? error = result.Error;
            result.Dispose();
            throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                SoftwareStagingPhase.ValidateOperation, error);
        }
        return new SoftwareDirectoryGuard(result);
    }

    private RootIdentitySnapshot RequireLiveOperationRoot()
    {
        RootIdentitySnapshot live = _operation.Root;
        if (!live.AncestryVerified
            || live.Identity != _operationRoot.Identity
            || !StringComparer.OrdinalIgnoreCase.Equals(
                live.CanonicalPath, _operationRoot.CanonicalPath)
            || _rootGuard.Snapshot.Identity != live.Identity)
            throw Failure(SoftwareStagingErrorCode.ContextMismatch,
                SoftwareStagingPhase.ValidateOperation);
        return live;
    }

    private void RequireActive()
    {
        if (_released)
            throw new ObjectDisposedException(nameof(ISoftwareStagedPackage));
    }

    private static SoftwareStagingException Failure(
        string code, SoftwareStagingPhase phase, Exception? inner = null) =>
        new(code, phase, inner);

    private sealed class OwnedDirectory(string path)
    {
        public string Path { get; } = path;
        public RootIdentity? Identity { get; set; }
        public bool Deleted { get; set; }
    }

    private sealed class OwnedFile(
        string path, long length, string sha256)
    {
        public string Path { get; } = path;
        public long Length { get; } = length;
        public string Sha256 { get; } = sha256;
        public RootIdentity? Identity { get; set; }
        public bool Deleted { get; set; }
    }
}
