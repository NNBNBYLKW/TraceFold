using System.Security.Cryptography;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>Owns a genuine operation use and its known children, never the pinned outer directory's deletion.</summary>
public sealed class ComicDirectoryStagingLease : IAsyncDisposable, IComicSourceStagingCapability
{
    private readonly ComicStageOperation _operation;
    private readonly IRootIdentityProbe _probe;
    private readonly List<ComicOwnedStagePath> _children = [];
    private readonly SemaphoreSlim _close = new(1, 1);
    private RootIdentityProbeResult? _outerGuard;
    private bool _released;
    private Guid? _ingestOperationId;
    internal ComicDirectoryStagingLease(ComicStageOperation operation, ComicSourceManifest manifest, IRootIdentityProbe probe)
    {
        _operation = operation; Manifest = manifest; _probe = probe;
        OuterRoot = operation.Root.CanonicalPath;
        PayloadPath = ComicDirectoryStager.Child(OuterRoot, "directory-payload");
        Staged = new(operation.Id, PayloadPath, manifest);
    }
    public Guid OperationId => _operation.Id;
    public string OuterRoot { get; }
    public string PayloadPath { get; }
    public ComicSourceManifest Manifest { get; }
    public StagedComicSource Staged { get; }
    public ComicSourceStagingKind StagingKind => _operation.Kind;
    public bool Verified { get; internal set; }
    public bool? ChildrenCleaned { get; private set; }
    public bool? OperationReleased { get; private set; } = false;
    public IReadOnlyList<string> KnownOwnedChildren => Array.AsReadOnly(_children.Select(child => child.Path).ToArray());
    internal FileStream? OpenWriter { get; set; }
    internal bool WritersClosed { get; set; } = true;
    internal void SetOuterGuard(RootIdentityProbeResult guard) => _outerGuard = guard;
    internal ComicSourcePreCopyRegistration? PreCopyRegistration { get; private set; }
    internal bool? RegistrationCallbackCompleted { get; set; } = false;

    internal ComicSourcePreCopyRegistration ObservePreCopyRegistration()
    {
        RequireActive();
        if (Verified || !WritersClosed || OperationReleased != false)
            throw new ComicException(ComicErrorCode.ContextMismatch);
        RootIdentitySnapshot liveRoot = RequireLiveOperationRoot();
        RootIdentity payloadIdentity = OriginalPayloadIdentity();
        return PreCopyRegistration ??= new(OperationId, StagingKind, OuterRoot, liveRoot.Identity,
            PayloadPath, payloadIdentity, Manifest);
    }

    public async Task<TResult> RunVerifiedPublishAsync<TResult>(Guid ingestOperationId,
        Func<ComicSourcePublishProof, CancellationToken, Task<TResult>> publish, CancellationToken cancellationToken)
    {
        if (ingestOperationId == Guid.Empty) throw new ArgumentException("comics.ingest_operation_required", nameof(ingestOperationId));
        ArgumentNullException.ThrowIfNull(publish);
        await _close.WaitAsync(cancellationToken);
        RootIdentityProbeResult? outer = null, payload = null;
        Exception? primary = null;
        try
        {
            RequireActive();
            cancellationToken.ThrowIfCancellationRequested();
            if (!Verified || !WritersClosed || OperationReleased != false
                || _operation.Kind is not (ComicSourceStagingKind.TemporaryWork or ComicSourceStagingKind.LibraryIncoming)
                || StagingKind != _operation.Kind
                || (_ingestOperationId is Guid bound && bound != ingestOperationId))
                throw new ComicException(ComicErrorCode.ContextMismatch);
            // The cached _operation.Root is receipt data. The actual use's Root
            // getter checks its original private session/epoch is still live.
            RootIdentitySnapshot liveRoot = RequireLiveOperationRoot();
            RootIdentity expectedPayload = OriginalPayloadIdentity();

            ControlledReparseGuard.RejectPath(OuterRoot, PayloadPath, includeCandidate: true);
            outer = _probe.Probe(OuterRoot);
            payload = _probe.Probe(PayloadPath);
            if (outer.State != RootIdentityProbeState.VerifiedExistingDirectory
                || outer.Handle is not { Snapshot.AncestryVerified: true } outerHandle
                || outerHandle.Snapshot.Identity != liveRoot.Identity
                || payload.State != RootIdentityProbeState.VerifiedExistingDirectory
                || payload.Handle is not { Snapshot.AncestryVerified: true } payloadHandle
                || payloadHandle.Snapshot.Identity != expectedPayload
                || !payloadHandle.Snapshot.AncestorIdentities.Contains(liveRoot.Identity))
                throw new ComicException(ComicErrorCode.SourceChanged);
            // These identity probes deny DELETE/rename. Close them before the
            // publisher moves the payload; retain the operation use and _close,
            // and require the publisher to compare the copied owned identities.
            payload.Dispose(); payload = null;
            outer.Dispose(); outer = null;
            cancellationToken.ThrowIfCancellationRequested();
            // Different semantic ids, paired once under this exact live lease.
            _ingestOperationId = ingestOperationId;
            return await publish(new ComicSourcePublishProof(Staged, ingestOperationId,
                liveRoot.Identity, expectedPayload, _operation.Kind), cancellationToken);
        }
        catch (Exception failure) { primary = failure; throw; }
        finally
        {
            var cleanup = new List<Exception>();
            try { payload?.Dispose(); } catch (Exception failure) { cleanup.Add(failure); }
            try { outer?.Dispose(); } catch (Exception failure) { cleanup.Add(failure); }
            _close.Release();
            if (cleanup.Count != 0)
            {
                if (primary is not null) primary.Data["comics.publish_probe_cleanup_failures"] = cleanup.ToArray();
                else throw new AggregateException("comics.publish_probe_cleanup_failed", cleanup);
            }
        }
    }

    internal void CreateDirectory(string path)
    {
        RequireActive(); RequireChild(path);
        var created = new List<string>();
        if (!OwnedSpaceDirectory.TryCreate(path, created)) throw new IOException("comics.stage_child_already_exists");
        var record = new ComicOwnedStagePath(path, true); _children.Add(record);
        using RootIdentityProbeResult result = _probe.Probe(path);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is not { Snapshot.AncestryVerified: true } handle
            || !handle.Snapshot.AncestorIdentities.Contains(_operation.Root.Identity))
            throw new ComicException(ComicErrorCode.ContextMismatch, result.Error);
        record.Identity = handle.Snapshot.Identity;
    }
    internal ComicOwnedStagePath RecordFile(string path)
    {
        RequireActive(); RequireChild(path); WritersClosed = false;
        var record = new ComicOwnedStagePath(path, false); _children.Add(record); return record;
    }

    public async Task CleanupChildrenAsync(CancellationToken cancellationToken)
    {
        await _close.WaitAsync(cancellationToken);
        try
        {
            RequireActive();
            if (!WritersClosed) throw new IOException("comics.stage_writer_close_unconfirmed");
            await CleanupCoreAsync(cancellationToken);
        }
        finally { _close.Release(); }
    }

    private async Task CleanupCoreAsync(CancellationToken token)
    {
        var failures = new List<Exception>();
        // Validate the owned container chain before deleting any file. A moved
        // payload replaced by an unrelated regular directory is not our child.
        foreach (ComicOwnedStagePath directory in _children.Where(child => child.Directory).OrderBy(child => child.Path.Length))
        {
            token.ThrowIfCancellationRequested();
            FileAttributes attributes;
            try { attributes = File.GetAttributes(directory.Path); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            ControlledReparseGuard.RejectPath(OuterRoot, directory.Path, includeCandidate: true);
            using RootIdentityProbeResult actual = _probe.Probe(directory.Path);
            if ((attributes & FileAttributes.Directory) == 0 || directory.Identity is null
                || actual.State != RootIdentityProbeState.VerifiedExistingDirectory
                || actual.Handle?.Snapshot.Identity != directory.Identity)
            { ChildrenCleaned = false; throw new IOException("comics.stage_owned_container_changed"); }
        }
        foreach (ComicOwnedStagePath child in _children.OrderBy(child => child.Directory ? 1 : 0)
            .ThenByDescending(child => child.Path.Length))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                RequireChild(child.Path);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(child.Path); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                ControlledReparseGuard.RejectPath(OuterRoot, child.Path, includeCandidate: true);
                if (child.Directory)
                {
                    if ((attributes & FileAttributes.Directory) == 0 || child.Identity is null)
                        throw new IOException("comics.stage_child_identity_unknown");
                    using (RootIdentityProbeResult actual = _probe.Probe(child.Path))
                    {
                        if (actual.State != RootIdentityProbeState.VerifiedExistingDirectory
                            || actual.Handle?.Snapshot.Identity != child.Identity)
                            throw new IOException("comics.stage_child_identity_changed");
                    }
                    // Unknown inserted members cause a nonempty failure; never recurse/sweep.
                    Directory.Delete(child.Path, recursive: false);
                }
                else
                {
                    if ((attributes & FileAttributes.Directory) != 0 || child.Length is null || child.Sha256 is null)
                        throw new IOException("comics.stage_child_content_unknown");
                    await using (var input = new FileStream(child.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        81920, FileOptions.Asynchronous))
                    {
                        if (input.Length != child.Length || Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != child.Sha256)
                            throw new IOException("comics.stage_child_content_changed");
                    }
                    File.Delete(child.Path);
                }
            }
            catch (OperationCanceledException) { ChildrenCleaned = null; throw; }
            catch (Exception failure) { failures.Add(failure); }
        }
        ChildrenCleaned = failures.Count == 0 ? true : false;
        if (failures.Count != 0) throw new AggregateException("comics.stage_owned_child_cleanup_failed", failures);
    }

    internal async Task CloseAfterFailureAsync(List<Exception> failures)
    {
        if (!WritersClosed) return; // Retain the genuine use; parent drain cannot pretend no writer remains.
        await _close.WaitAsync(CancellationToken.None);
        try { await CloseCoreAsync(failures); }
        finally { _close.Release(); }
    }

    private async Task<ComicDirectoryStagePhase?> CloseCoreAsync(List<Exception> failures)
    {
        if (_released) return null;
        ComicDirectoryStagePhase? firstPhase = null;
        try { await CleanupCoreAsync(CancellationToken.None); }
        catch (Exception failure) { failures.Add(failure); firstPhase = ComicDirectoryStagePhase.CleanupChildren; }
        try { _outerGuard?.Dispose(); _outerGuard = null; }
        catch (Exception failure) { failures.Add(failure); firstPhase ??= ComicDirectoryStagePhase.ReleaseOperation; }
        try { await _operation.Use.DisposeAsync(); OperationReleased = true; }
        catch (Exception failure) { OperationReleased = null; failures.Add(failure); firstPhase ??= ComicDirectoryStagePhase.ReleaseOperation; }
        _released = true;
        return firstPhase;
    }

    public async ValueTask DisposeAsync()
    {
        await _close.WaitAsync(CancellationToken.None);
        try
        {
            if (_released) return;
            if (!WritersClosed)
            {
                if (OpenWriter is null) throw new IOException("comics.stage_writer_close_unconfirmed");
                var handle = OpenWriter.SafeFileHandle;
                try { await OpenWriter.DisposeAsync(); }
                finally { WritersClosed = handle.IsClosed; if (WritersClosed) OpenWriter = null; }
                if (!WritersClosed) throw new IOException("comics.stage_writer_close_unconfirmed");
            }
            var failures = new List<Exception>();
            ComicDirectoryStagePhase? firstPhase = await CloseCoreAsync(failures);
            if (failures.Count != 0) throw new ComicDirectoryStagingException(firstPhase ?? ComicDirectoryStagePhase.CleanupChildren,
                OperationId, OuterRoot, PayloadPath, KnownOwnedChildren, failures[0], failures.Skip(1),
                ChildrenCleaned, OperationReleased, retainedOperationUse: OperationReleased is null ? _operation.Use : null);
        }
        finally { _close.Release(); }
    }
    private void RequireActive()
    { if (_released) throw new ObjectDisposedException(nameof(ComicDirectoryStagingLease)); }
    private RootIdentitySnapshot RequireLiveOperationRoot()
    {
        RootIdentitySnapshot live = _operation.Use switch
        {
            IManagedSpaceOperation managed when managed.OperationId == OperationId
                && ((_operation.Kind == ComicSourceStagingKind.TemporaryWork && managed.Purpose == ManagedWorkRootPurpose.TemporaryWork)
                    || (_operation.Kind == ComicSourceStagingKind.LibraryIncoming && managed.Purpose == ManagedWorkRootPurpose.LibraryIncoming)) => managed.Root,
            ILegacySpaceOperation legacy when legacy.OperationId == OperationId
                && ((_operation.Kind == ComicSourceStagingKind.TemporaryWork && legacy.Purpose == LegacyWorkRootPurpose.TemporaryWork)
                    || (_operation.Kind == ComicSourceStagingKind.LibraryIncoming && legacy.Purpose == LegacyWorkRootPurpose.LibraryIncoming)) => legacy.Root,
            _ => throw new ComicException(ComicErrorCode.ContextMismatch)
        };
        if (!live.AncestryVerified || live.Identity != _operation.Root.Identity
            || !StringComparer.OrdinalIgnoreCase.Equals(live.CanonicalPath, OuterRoot)
            || _outerGuard?.Handle?.Snapshot.Identity != live.Identity)
            throw new ComicException(ComicErrorCode.ContextMismatch);
        return live;
    }
    private RootIdentity OriginalPayloadIdentity() => _children.SingleOrDefault(child => child.Directory
        && StringComparer.OrdinalIgnoreCase.Equals(child.Path, PayloadPath))?.Identity
        ?? throw new ComicException(ComicErrorCode.ContextMismatch);
    private void RequireChild(string path)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(ControlledPathGuard.RequireDescendant(OuterRoot, path), path))
            throw new ComicException(ComicErrorCode.ContextMismatch);
    }
}
