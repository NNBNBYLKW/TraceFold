using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>Owned operation staging only; no physical publication, asset transaction or original-source deletion.</summary>
public sealed class ComicDirectoryStager
{
    private readonly Func<CancellationToken, ValueTask<IAsyncDisposable>> _acquire;
    private readonly IComicDirectoryReader _reader;
    private readonly IRootIdentityProbe _probe;
    private readonly Action<ComicDirectoryStagePhase>? _faultForFixture;
    private readonly ComicDirectoryReadLimits _limits;
    private readonly ComicSourceStagingKind _kind;
    public ComicSourceStagingKind StagingKind => _kind;
    private ComicDirectoryStager(Func<CancellationToken, ValueTask<IAsyncDisposable>> acquire,
        IComicDirectoryReader reader, IRootIdentityProbe? probe, Action<ComicDirectoryStagePhase>? faultForFixture,
        ComicDirectoryReadLimits? limits, ComicSourceStagingKind kind = ComicSourceStagingKind.TemporaryWork)
    { _acquire = acquire; _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _probe = probe ?? new Win32RootIdentityResolver(); _faultForFixture = faultForFixture;
        _limits = limits ?? new(); _limits.Validate(); _kind = kind; }

    internal ComicDirectoryStager ForLegacyLibraryIncoming(
        ILegacySpaceOperations operations, string existingLibraryRoot)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentException.ThrowIfNullOrWhiteSpace(existingLibraryRoot);
        return new(
            async token => await operations.CreateOwnedLibraryIncomingRootAsync(
                existingLibraryRoot,
                token),
            _reader,
            _probe,
            _faultForFixture,
            _limits,
            ComicSourceStagingKind.LibraryIncoming);
    }

    public static ComicDirectoryStager ForManaged(IManagedSpaceOperations operations, IComicDirectoryReader reader,
        IRootIdentityProbe? probe = null, Action<ComicDirectoryStagePhase>? faultForFixture = null,
        ComicDirectoryReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        return new(async token => await operations.CreateOwnedWorkRootAsync(ManagedWorkRootPurpose.TemporaryWork, token),
            reader, probe, faultForFixture, limits);
    }
    public static ComicDirectoryStager ForLegacy(ILegacySpaceOperations operations, IComicDirectoryReader reader,
        IRootIdentityProbe? probe = null, Action<ComicDirectoryStagePhase>? faultForFixture = null,
        ComicDirectoryReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        return new(async token => await operations.CreateOwnedWorkRootAsync(LegacyWorkRootPurpose.TemporaryWork, token),
            reader, probe, faultForFixture, limits);
    }

    public static ComicDirectoryStager ForManagedLibraryIncoming(IManagedSpaceOperations operations,
        IComicDirectoryReader reader, string existingLibraryRoot, IRootIdentityProbe? probe = null,
        Action<ComicDirectoryStagePhase>? faultForFixture = null, ComicDirectoryReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentException.ThrowIfNullOrWhiteSpace(existingLibraryRoot);
        return new(async token => await operations.CreateOwnedLibraryIncomingRootAsync(existingLibraryRoot, token),
            reader, probe, faultForFixture, limits, ComicSourceStagingKind.LibraryIncoming);
    }

    public static ComicDirectoryStager ForLegacyLibraryIncoming(ILegacySpaceOperations operations,
        IComicDirectoryReader reader, string existingLibraryRoot, IRootIdentityProbe? probe = null,
        Action<ComicDirectoryStagePhase>? faultForFixture = null, ComicDirectoryReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentException.ThrowIfNullOrWhiteSpace(existingLibraryRoot);
        return new(async token => await operations.CreateOwnedLibraryIncomingRootAsync(existingLibraryRoot, token),
            reader, probe, faultForFixture, limits, ComicSourceStagingKind.LibraryIncoming);
    }

    public Task<ComicDirectoryStagingLease> StageAsync(ComicSourceLocation source, ComicSourceManifest expected,
        CancellationToken cancellationToken)
    {
        if (_kind == ComicSourceStagingKind.LibraryIncoming)
            return Task.FromException<ComicDirectoryStagingLease>(new ComicException(ComicErrorCode.ContextMismatch));
        return StageAsync(source, expected, static (_, _) => Task.CompletedTask, cancellationToken);
    }

    public async Task<ComicDirectoryStagingLease> StageAsync(ComicSourceLocation source, ComicSourceManifest expected,
        Func<ComicSourcePreCopyRegistration, CancellationToken, Task> beforeFirstCopy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(beforeFirstCopy);
        if (source.Kind != ComicSourceKind.ImageDirectory || expected.Kind != ComicSourceKind.ImageDirectory
            || expected.DirectoryFiles is null || expected.Directories is null || !Path.IsPathFullyQualified(source.FullPath))
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        if ((source.ExpectedSourceSha256 is { } sha && ComicArchiveManifest.RequireSha256(sha) != expected.SourceSha256)
            || (source.ExpectedSourceLength is long length && length != expected.SourceLength))
            throw new ComicException(ComicErrorCode.SourceChanged);
        RequireBudget(expected);
        ComicDirectoryStagePhase phase = ComicDirectoryStagePhase.AcquireOperation;
        ComicStageOperation? operation = null;
        IAsyncDisposable? ownedUse = null;
        Guid? observedId = null;
        RootIdentitySnapshot? observedRoot = null;
        bool? operationReleased = null;
        ComicDirectoryStagingLease? stage = null;
        var guards = new List<RootIdentityProbeResult>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Adopt the actual capability before invoking any of its metadata getters.
            ownedUse = await _acquire(cancellationToken);
            operationReleased = false;
            ComicSourceStagingKind kind;
            if (ownedUse is IManagedSpaceOperation managed)
            {
                observedId = managed.OperationId; observedRoot = managed.Root;
                kind = managed.Purpose switch
                {
                    ManagedWorkRootPurpose.TemporaryWork => ComicSourceStagingKind.TemporaryWork,
                    ManagedWorkRootPurpose.LibraryIncoming => ComicSourceStagingKind.LibraryIncoming,
                    _ => throw new ComicException(ComicErrorCode.ContextMismatch)
                };
            }
            else if (ownedUse is ILegacySpaceOperation legacy)
            {
                observedId = legacy.OperationId; observedRoot = legacy.Root;
                kind = legacy.Purpose switch
                {
                    LegacyWorkRootPurpose.TemporaryWork => ComicSourceStagingKind.TemporaryWork,
                    LegacyWorkRootPurpose.LibraryIncoming => ComicSourceStagingKind.LibraryIncoming,
                    _ => throw new ComicException(ComicErrorCode.ContextMismatch)
                };
            }
            else throw new ComicException(ComicErrorCode.ContextMismatch);
            if (kind != _kind) throw new ComicException(ComicErrorCode.ContextMismatch);
            operation = new(ownedUse, observedId.Value,
                observedRoot ?? throw new ComicException(ComicErrorCode.ContextMismatch), kind);
            stage = new ComicDirectoryStagingLease(operation, expected, _probe);
            Reach(phase);
            phase = ComicDirectoryStagePhase.VerifyRoots; Reach(phase);
            if (operation.Id == Guid.Empty || !operation.Root.AncestryVerified)
                throw new ComicException(ComicErrorCode.ContextMismatch);
            RootIdentitySnapshot outer = Probe(operation.Root.CanonicalPath, guards);
            if (outer.Identity != operation.Root.Identity) throw new ComicException(ComicErrorCode.SourceChanged);
            RootIdentitySnapshot original = Probe(source.FullPath, guards);
            if (Overlaps(original, outer)) throw new ComicException(ComicErrorCode.ContextMismatch);
            stage.SetOuterGuard(guards[0]); guards.RemoveAt(0);
            string originalRoot = original.CanonicalPath;
            phase = ComicDirectoryStagePhase.VerifySource; Reach(phase);
            await RequireManifestAsync(originalRoot, expected, cancellationToken);
            phase = ComicDirectoryStagePhase.CreatePayload; Reach(phase);
            stage.CreateDirectory(stage.PayloadPath);
            ComicSourcePreCopyRegistration registration = stage.ObservePreCopyRegistration();
            // Pin the original empty payload through registration and copying.
            // This guard is released before StageAsync returns, never across Publish's Move.
            RootIdentitySnapshot pinnedPayload = Probe(stage.PayloadPath, guards);
            if (pinnedPayload.Identity != registration.PayloadIdentity
                || !pinnedPayload.AncestorIdentities.Contains(registration.StageRootIdentity))
                throw new ComicException(ComicErrorCode.SourceChanged);
            phase = ComicDirectoryStagePhase.RegisterBeforeCopy; Reach(phase);
            stage.RegistrationCallbackCompleted = null; // Callback may commit then fail; no DB outcome is invented.
            await beforeFirstCopy(registration, cancellationToken);
            stage.RegistrationCallbackCompleted = true;
            cancellationToken.ThrowIfCancellationRequested();
            _ = stage.ObservePreCopyRegistration(); // Actual use/session must remain live after the persistence await.
            foreach (string relative in expected.Directories.OrderBy(path => path.Count(character => character == '/'))
                .ThenBy(path => path, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                stage.CreateDirectory(Child(stage.PayloadPath, relative));
            }
            phase = ComicDirectoryStagePhase.CopyFiles; Reach(phase);
            foreach (ComicDirectoryFile file in expected.DirectoryFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string input = Child(originalRoot, file.RelativePath), output = Child(stage.PayloadPath, file.RelativePath);
                ControlledReparseGuard.RejectPath(originalRoot, input, includeCandidate: true);
                ControlledReparseGuard.RejectPath(stage.OuterRoot, output, includeCandidate: true);
                await CopyAsync(input, output, file, stage, cancellationToken);
            }
            phase = ComicDirectoryStagePhase.VerifyTarget; Reach(phase);
            await RequireManifestAsync(stage.PayloadPath, expected, cancellationToken);
            await RequireManifestAsync(originalRoot, expected, cancellationToken);
            foreach (RootIdentityProbeResult guard in guards) guard.Dispose(); guards.Clear();
            stage.Verified = true;
            phase = ComicDirectoryStagePhase.Ready; Reach(phase);
            return stage;
        }
        catch (Exception primary)
        {
            var cleanup = new List<Exception>();
            foreach (RootIdentityProbeResult guard in guards)
                try { guard.Dispose(); } catch (Exception failure) { cleanup.Add(failure); }
            if (stage is not null) await stage.CloseAfterFailureAsync(cleanup);
            else if (ownedUse is not null)
            {
                try { await ownedUse.DisposeAsync(); operationReleased = true; }
                catch (Exception failure) { operationReleased = null; cleanup.Add(failure); }
            }
            bool? released = stage is not null ? stage.OperationReleased : operationReleased;
            throw new ComicDirectoryStagingException(phase, operation?.Id ?? observedId,
                operation?.Root.CanonicalPath ?? observedRoot?.CanonicalPath,
                stage?.PayloadPath, stage?.KnownOwnedChildren ?? [], primary, cleanup,
                stage?.ChildrenCleaned, released,
                stage is { WritersClosed: false } ? stage : null,
                released != true ? ownedUse : null,
                stage?.PreCopyRegistration, stage?.RegistrationCallbackCompleted);
        }
    }

    private async Task RequireManifestAsync(string root, ComicSourceManifest expected, CancellationToken token)
    {
        ComicSourceManifest actual = await _reader.IndexAsync(root, expected.Pages.Select(page => page.RelativePath).ToArray(), token);
        if (actual.SourceSha256 != expected.SourceSha256 || actual.SourceLength != expected.SourceLength
            || !actual.Pages.SequenceEqual(expected.Pages) || !actual.DirectoryFiles!.SequenceEqual(expected.DirectoryFiles!)
            || !actual.Directories!.SequenceEqual(expected.Directories!)) throw new ComicException(ComicErrorCode.SourceChanged);
    }
    private RootIdentitySnapshot Probe(string path, List<RootIdentityProbeResult> guards)
    {
        RootIdentityProbeResult result = _probe.Probe(path); guards.Add(result);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is not { Snapshot.AncestryVerified: true } handle)
            throw new ComicException(ComicErrorCode.ContextMismatch, result.Error);
        return handle.Snapshot;
    }
    private static bool Overlaps(RootIdentitySnapshot first, RootIdentitySnapshot second) => first.Identity == second.Identity
        || first.AncestorIdentities.Contains(second.Identity) || second.AncestorIdentities.Contains(first.Identity);
    internal static string Child(string root, string relative)
    {
        ComicDirectoryIdentity.RequireRelativePath(relative);
        return ControlledPathGuard.RequireDescendant(root, Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
    }
    private void Reach(ComicDirectoryStagePhase phase) => _faultForFixture?.Invoke(phase);
    private void RequireBudget(ComicSourceManifest manifest)
    {
        if (manifest.DirectoryFiles!.Count + manifest.Directories!.Count > _limits.MaximumMembers
            || manifest.SourceLength > _limits.MaximumTotalFileBytes) throw new ComicException(ComicErrorCode.ArchiveLimit);
        HashSet<string> pages = manifest.Pages.Select(page => page.RelativePath).ToHashSet(StringComparer.Ordinal);
        HashSet<string> directories = manifest.Directories.ToHashSet(StringComparer.Ordinal);
        foreach (ComicDirectoryFile file in manifest.DirectoryFiles)
            if (file.ContentLength > (pages.Contains(file.RelativePath) ? _limits.MaximumPageBytes : _limits.MaximumOtherFileBytes))
                throw new ComicException(ComicErrorCode.ArchiveLimit);
        foreach (string path in manifest.Directories.Concat(manifest.DirectoryFiles.Select(file => file.RelativePath)))
            if (Encoding.UTF8.GetByteCount(path) > _limits.MaximumRelativePathBytes
                || path.Count(character => character == '/') + (directories.Contains(path) ? 1 : 0) > _limits.MaximumDepth)
                throw new ComicException(ComicErrorCode.ArchiveLimit);
    }

    private static async Task CopyAsync(string source, string target, ComicDirectoryFile expected,
        ComicDirectoryStagingLease stage, CancellationToken token)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        if (input.Length != expected.ContentLength) throw new ComicException(ComicErrorCode.SourceChanged);
        var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
        ComicOwnedStagePath record = stage.RecordFile(target);
        stage.OpenWriter = output;
        SafeFileHandle handle = output.SafeFileHandle;
        Exception? primary = null;
        try
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920]; long length = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) != 0)
            {
                length = checked(length + count);
                if (length > expected.ContentLength) throw new ComicException(ComicErrorCode.SourceChanged);
                hash.AppendData(buffer.AsSpan(0, count)); await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            string sha = Convert.ToHexString(hash.GetHashAndReset());
            if (length != expected.ContentLength || sha != expected.ContentSha256) throw new ComicException(ComicErrorCode.SourceChanged);
            await output.FlushAsync(token); record.Length = length; record.Sha256 = sha;
        }
        catch (Exception failure) { primary = failure; throw; }
        finally
        {
            if (record.Sha256 is null)
            {
                try { await output.FlushAsync(CancellationToken.None); output.Position = 0;
                    record.Length = output.Length; record.Sha256 = Convert.ToHexString(await SHA256.HashDataAsync(output, CancellationToken.None)); }
                catch (Exception failure) { if (primary is not null) primary.Data["comics.partial_copy_observation_failure"] = failure; }
            }
            try { await output.DisposeAsync(); }
            catch (Exception failure) when (primary is not null) { primary.Data["comics.copy_close_failure"] = failure; }
            finally { stage.WritersClosed = handle.IsClosed; if (stage.WritersClosed) stage.OpenWriter = null; }
        }
    }
}

internal sealed record ComicStageOperation(IAsyncDisposable Use, Guid Id, RootIdentitySnapshot Root, ComicSourceStagingKind Kind)
{
    // Preserve existing internal fixture construction; false is never a grant.
    internal ComicStageOperation(IAsyncDisposable Use, Guid Id, RootIdentitySnapshot Root, bool Temporary)
        : this(Use, Id, Root, Temporary ? ComicSourceStagingKind.TemporaryWork : (ComicSourceStagingKind)(-1)) { }
}
internal sealed class ComicOwnedStagePath(string path, bool directory)
{
    public string Path { get; } = path;
    public bool Directory { get; } = directory;
    public RootIdentity? Identity { get; set; }
    public long? Length { get; set; }
    public string? Sha256 { get; set; }
}
