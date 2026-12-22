using System.Security.Cryptography;
using System.Collections.Frozen;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private sealed partial class RelocationMaintenance
    {
        private sealed record InventoryFile(string RelativePath, long Length, string Sha256,
            DateTime CreatedUtc, DateTime ModifiedUtc, FileAttributes Attributes);
        private sealed record Inventory(string[] Directories, InventoryFile[] Files, string Sha256);
        private Inventory? _inventory;
        private ManagedSpaceRelocationCopyResult? _copy;
        private readonly Dictionary<string, RootIdentity> _createdDirectories = new(StringComparer.OrdinalIgnoreCase);
        private FileStream? _sourceSnapshotPin;
        private readonly List<FileStream> _trackedStreams = [];
        private string? _sourceMainSha;
        private long _sourceMainLength;

        public async ValueTask<IManagedSpaceRelocationTarget> CreateTargetAsync(CancellationToken token)
            => await RunIo(async () =>
            {
                RequireClosedSource();
                if (_targetFacade is not null) return (IManagedSpaceRelocationTarget)_targetFacade;
                _inventory ??= await CaptureInventory(SourceContext, token).ConfigureAwait(false);
                _sourceDatabasePin ??= OpenReadPinned(DatabasePath(SourceContext));
                _sourceMainLength = _sourceDatabasePin.Length;
                _sourceMainSha ??= await HashStream(_sourceDatabasePin, token).ConfigureAwait(false);
                using SpaceRegistryFile.Session locked = RequireCurrent();
                if (_targetCreationAttempted) throw new SpaceClaimException("migration.target_creation_requires_explicit_recovery");
                var reserved = new WriterRootRegistration(_journal!.TargetParentPath, _journal.TargetParentIdentity, _journal.TargetSuffix);
                WriterRootReservation candidate = _owner.RequireFreshLeaf(reserved, _guards, locked.NamespaceSnapshot);
                RequireDisjointCandidate(candidate, locked, _journal.SourceWriter);
                string targetPath = Path.Combine(candidate.Anchor.CanonicalPath, candidate.UnresolvedComponents.Single());
                _targetCreationAttempted = true;
                if (!OwnedSpaceDirectory.TryCreate(targetPath, _knownPaths))
                    throw new SpaceClaimException("migration.target_already_exists");
                _createdTarget = true;
                IRootIdentityHandle rootHandle = _owner._resolver.Resolve(targetPath);
                _targetGuards.Add(rootHandle);
                RootIdentitySnapshot root = rootHandle.Snapshot;
                if (!root.AncestryVerified || root.Identity == candidate.Anchor.Identity
                    || !root.AncestorIdentities.Contains(candidate.Anchor.Identity))
                    throw new SpaceClaimException("migration.exclusive_target_parent_changed");
                _owner.RequireDirectCreatedParent(root, candidate.Anchor.Identity, _guards);
                _createdDirectories.Add("", root.Identity);
                foreach (string role in Roles())
                {
                    string path = Path.Combine(root.CanonicalPath, role);
                    if (!OwnedSpaceDirectory.TryCreate(path, _knownPaths)) throw new SpaceClaimException("migration.target_role_exists");
                    IRootIdentityHandle roleHandle = _owner._resolver.Resolve(path);
                    _targetGuards.Add(roleHandle);
                    if (!roleHandle.Snapshot.AncestorIdentities.Contains(root.Identity))
                        throw new SpaceClaimException("migration.target_role_identity_changed");
                    _createdDirectories.Add(role, roleHandle.Snapshot.Identity);
                }
                byte[] descriptor = _descriptorBytes ?? throw new SpaceClaimException("migration.source_descriptor_missing");
                string descriptorPath = Path.Combine(root.CanonicalPath, SpaceDescriptorContract.RelativeFileName);
                using (var output = new FileStream(descriptorPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    _knownPaths.Add(descriptorPath);
                    Win32RootIdentityResolver.RequireExactRegularFile(output, descriptorPath);
                    output.Write(descriptor);
                    output.Flush(flushToDisk: true);
                }
                _targetContext = JsonRootClaimCoordinator.ReadContext(root);
                if (_targetContext.SpaceId != SourceContext.SpaceId || _targetContext.DescriptorSha256 != SourceContext.DescriptorSha256)
                    throw new SpaceClaimException("migration.target_descriptor_conflict");
                _targetReference = new(Guid.NewGuid(), _owner._processEpoch, SourceContext.SpaceId, root.Identity);
                SpaceCreationIntent.CreateIncomplete(root, _targetReference, _targetContext.DescriptorSha256, _knownPaths);
                var targetOwner = new SpaceRootRegistration(_targetContext.SpaceId, root.CanonicalPath, root.Identity,
                    _targetContext.DescriptorSha256);
                ManagedRelocationJournal nextJournal = _journal.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, targetOwner,
                    new(InventorySha256: _inventory.Sha256, SourceMainSha256: _sourceMainSha, SourceMainLength: _sourceMainLength));
                Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions), nextJournal);
                _targetFacade = new(this);
                UpdateReceipt();
                return (IManagedSpaceRelocationTarget)_targetFacade;
            }, token).ConfigureAwait(false);

        public async ValueTask<ManagedSpaceRelocationCopyResult> CopyAndVerifyFilesAsync(CancellationToken token)
            => await RunIo(async () =>
            {
                RequireClosedSource();
                if (_targetContext is null || _targetFacade is null || _inventory is null)
                    throw new SpaceClaimException("migration.owned_target_required");
                _targetFacade.RequireCountedUse();
                using (SpaceRegistryFile.Session current = RequireCurrent()) { }
                if (_copy is not null)
                {
                    await VerifyCopiedFiles(token).ConfigureAwait(false);
                    return _copy;
                }
                // Preserve the canonical pre-rebind backup as a separate owned checkpoint.
                // The staged database will subsequently be mutated by rebase/audio steps.
                string snapshotName = ManagedRelocationJournal.SnapshotName(MigrationId);
                string snapshotPath = Path.Combine(_targetContext.DataRoot.CanonicalPath, snapshotName);
                using (IRootIdentityHandle parent = RequireCreatedDirectory(""))
                await using (FileStream input = OpenReadPinned(DatabasePath(_targetContext)))
                {
                    await using var output = new FileStream(snapshotPath, FileMode.CreateNew, FileAccess.ReadWrite,
                        FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    _trackedStreams.Add(output);
                    _knownPaths.Add(snapshotPath);
                    Win32RootIdentityResolver.RequireExactRegularFile(output, snapshotPath);
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                _sourceSnapshotPin = OpenReadPinned(snapshotPath);
                long snapshotLength = _sourceSnapshotPin.Length;
                string snapshotSha = await HashStream(_sourceSnapshotPin, token).ConfigureAwait(false);
                using (SpaceRegistryFile.Session locked = RequireCurrent())
                {
                    var evidence = new ManagedRelocationEvidence(_inventory.Sha256, snapshotSha, snapshotLength,
                        SourceSnapshotRelativePath: snapshotName, SourceMainSha256: _sourceMainSha, SourceMainLength: _sourceMainLength);
                    Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                        _journal!.Advance(ManagedSpaceRelocationCheckpoint.SnapshotFixed, evidence: evidence));
                }
                foreach (string relative in _inventory.Directories.OrderBy(path => path.Count(character => character == '/'))
                             .ThenBy(path => path, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    if (_createdDirectories.ContainsKey(relative)) continue;
                    string parentRelative = ParentRelative(relative);
                    using IRootIdentityHandle parent = RequireCreatedDirectory(parentRelative);
                    string path = Member(_targetContext, relative);
                    if (!OwnedSpaceDirectory.TryCreate(path, _knownPaths)) throw new SpaceClaimException("migration.copy_directory_exists");
                    using IRootIdentityHandle created = _owner._resolver.Resolve(path);
                    if (!created.Snapshot.AncestryVerified || !created.Snapshot.AncestorIdentities.Contains(parent.Snapshot.Identity))
                        throw new SpaceClaimException("migration.copy_directory_changed");
                    _createdDirectories.Add(relative, created.Snapshot.Identity);
                }
                foreach (InventoryFile file in _inventory.Files)
                {
                    token.ThrowIfCancellationRequested();
                    using IRootIdentityHandle sourceParent = RequireDirectory(SourceContext, ParentRelative(file.RelativePath));
                    using IRootIdentityHandle targetParent = RequireCreatedDirectory(ParentRelative(file.RelativePath));
                    string sourcePath = Member(SourceContext, file.RelativePath);
                    string targetPath = Member(_targetContext, file.RelativePath);
                    await using (FileStream input = OpenReadPinned(sourcePath))
                    {
                        if (input.Length != file.Length) throw new SpaceClaimException("migration.source_inventory_changed");
                        string beforeHash = await HashStream(input, token).ConfigureAwait(false);
                        if (beforeHash != file.Sha256) throw new SpaceClaimException("migration.source_inventory_changed");
                        input.Position = 0;
                        await using var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.ReadWrite,
                            FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        _trackedStreams.Add(output);
                        _knownPaths.Add(targetPath);
                        Win32RootIdentityResolver.RequireExactRegularFile(output, targetPath);
                        await input.CopyToAsync(output, token).ConfigureAwait(false);
                        await output.FlushAsync(token).ConfigureAwait(false);
                        output.Flush(flushToDisk: true);
                        if (output.Length != file.Length) throw new SpaceClaimException("migration.target_copy_length");
                    }
                    File.SetCreationTimeUtc(targetPath, file.CreatedUtc);
                    File.SetLastWriteTimeUtc(targetPath, file.ModifiedUtc);
                    File.SetAttributes(targetPath, file.Attributes & (FileAttributes.Hidden | FileAttributes.System
                        | FileAttributes.ReadOnly | FileAttributes.Archive | FileAttributes.NotContentIndexed));
                }
                await VerifyCopiedFiles(token).ConfigureAwait(false);
                Inventory sourceAfter = await CaptureInventory(SourceContext, token).ConfigureAwait(false);
                if (sourceAfter.Sha256 != _inventory.Sha256) throw new SpaceClaimException("migration.source_inventory_changed");
                var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (InventoryFile file in _inventory.Files)
                foreach (string role in new[] { SpaceDescriptorContract.InboxDirectory, SpaceDescriptorContract.LibraryDirectory,
                             SpaceDescriptorContract.WorkDirectory })
                    if (file.RelativePath.StartsWith(role + "/", StringComparison.OrdinalIgnoreCase))
                        identities.Add(role + '\u001f' + file.RelativePath[(role.Length + 1)..]);
                _copy = new(_inventory.Sha256, _inventory.Files.LongLength, _inventory.Files.Sum(file => file.Length),
                    Array.AsReadOnly(_knownPaths.ToArray()), identities.ToFrozenSet(StringComparer.OrdinalIgnoreCase));
                UpdateReceipt();
                return _copy;
            }, token).ConfigureAwait(false);

        public async ValueTask<ManagedSpaceOwnershipTransferFacts> CreateReviewAsync(ManagedSpaceRelocationDatabaseFacts databaseFacts,
            CancellationToken token) => await RunIo(async () =>
            {
                RequireClosedSource();
                databaseFacts.Validate();
                if (_copy is null || _targetContext is null || _targetFacade?.IsClosed != true
                    || _sourceSnapshotPin is null || _inventory is null)
                    throw new SpaceClaimException("migration.closed_verified_target_required");
                if (_sourceSnapshotPin.Length != databaseFacts.SourceDatabaseLength
                    || await HashStream(_sourceSnapshotPin, token).ConfigureAwait(false) != databaseFacts.SourceDatabaseSha256)
                    throw new SpaceClaimException("migration.source_snapshot_changed");
                await VerifyCopiedFiles(token).ConfigureAwait(false);
                if ((await CaptureInventory(SourceContext, token).ConfigureAwait(false)).Sha256 != _inventory.Sha256)
                    throw new SpaceClaimException("migration.source_inventory_changed");
                await RequireSourceMainUnchanged(token).ConfigureAwait(false);
                (long length, string sha) = await Fingerprint(DatabasePath(_targetContext), token).ConfigureAwait(false);
                if (length != databaseFacts.TargetDatabaseLength || sha != databaseFacts.TargetDatabaseSha256)
                    throw new SpaceClaimException("migration.target_database_changed");
                using (SpaceRegistryFile.Session locked = RequireCurrent())
                {
                    ManagedRelocationEvidence evidence = _journal!.Evidence with
                    {
                        TargetDatabaseLength = length, TargetDatabaseSha256 = sha,
                        AppliedMigrations = Array.AsReadOnly(databaseFacts.AppliedMigrations.ToArray())
                    };
                    if (_journal.Checkpoint == ManagedSpaceRelocationCheckpoint.SnapshotFixed)
                        Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                            _journal.Advance(ManagedSpaceRelocationCheckpoint.TargetVerified, evidence: evidence));
                }
                using (SpaceRegistryFile.Session locked = RequireCurrent())
                {
                    if (_journal!.Checkpoint == ManagedSpaceRelocationCheckpoint.TargetVerified)
                    {
                        string contentHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                        { MigrationId, Source = SourceContext.DescriptorSha256, Target = _targetContext.DescriptorSha256,
                            _inventory.Sha256, Database = databaseFacts, Epoch = _epoch })));
                        ManagedRelocationEvidence evidence = _journal.Evidence with
                        { ReviewInputRegistryGeneration = locked.Document.Generation, ReviewInputRegistrySha256 = locked.RegistryRawSha256,
                            ReviewSha256 = contentHash };
                        Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                            _journal.Advance(ManagedSpaceRelocationCheckpoint.Reviewed, evidence: evidence));
                    }
                }
                _review = new(MigrationId, SourceContext.SpaceId, SourceContext.DataRoot, _targetContext.DataRoot,
                    SourceContext.DescriptorSha256, _targetContext.DescriptorSha256, _expectedGeneration, _expectedSha,
                    _inventory.Sha256, databaseFacts.SourceDatabaseLength, databaseFacts.SourceDatabaseSha256,
                    length, sha, databaseFacts.AppliedMigrations, _epoch);
                return _review;
            }, token).ConfigureAwait(false);

        private async Task<Inventory> CaptureInventory(SpaceContext context, CancellationToken token)
        {
            var directories = new List<string>();
            var files = new List<InventoryFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int entries = 0, pathCharacters = 0;
            var pending = new Stack<string>(); pending.Push("");
            while (pending.TryPop(out string? relativeDirectory))
            {
                token.ThrowIfCancellationRequested();
                if (relativeDirectory.Count(character => character == '/') > 128)
                    throw new SpaceClaimException("migration.inventory_depth_limit");
                using IRootIdentityHandle directory = RequireDirectory(context, relativeDirectory);
                foreach (string path in Directory.EnumerateFileSystemEntries(directory.Snapshot.CanonicalPath, "*", new EnumerationOptions
                         { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false }))
                {
                    token.ThrowIfCancellationRequested();
                    string relative = Path.GetRelativePath(context.DataRoot.CanonicalPath, path).Replace('\\', '/');
                    if (++entries > 100_000 || (pathCharacters = checked(pathCharacters + relative.Length)) > 16 * 1024 * 1024)
                        throw new SpaceClaimException("migration.inventory_limit");
                    if (!seen.Add(relative)) throw new SpaceClaimException("migration.inventory_case_collision");
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new SpaceClaimException("migration.reparse_not_supported");
                    if ((attributes & FileAttributes.Directory) != 0)
                    { directories.Add(relative); pending.Push(relative); continue; }
                    if (Excluded(relative) || context.DataRoot.Identity == _targetContext?.DataRoot.Identity
                        && relative == ManagedRelocationJournal.SnapshotName(MigrationId)) continue;
                    await using FileStream stream = OpenReadPinned(path);
                    var info = new FileInfo(path); info.Refresh();
                    string sha = await HashStream(stream, token).ConfigureAwait(false);
                    files.Add(new(relative, stream.Length, sha, info.CreationTimeUtc, info.LastWriteTimeUtc, info.Attributes));
                }
            }
            string[] orderedDirectories = directories.Order(StringComparer.Ordinal).ToArray();
            InventoryFile[] orderedFiles = files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { Directories = orderedDirectories, Files = orderedFiles })));
            return new(orderedDirectories, orderedFiles, hash);
        }

        private async Task VerifyCopiedFiles(CancellationToken token)
        {
            if (_inventory is null || _targetContext is null) throw new SpaceClaimException("migration.copy_inventory_missing");
            foreach (InventoryFile file in _inventory.Files)
            {
                using IRootIdentityHandle directory = RequireCreatedDirectory(ParentRelative(file.RelativePath));
                (long length, string sha) = await Fingerprint(Member(_targetContext, file.RelativePath), token).ConfigureAwait(false);
                if (length != file.Length || sha != file.Sha256) throw new SpaceClaimException("migration.target_inventory_changed");
            }
            Inventory actual = await CaptureInventory(_targetContext, token).ConfigureAwait(false);
            if (!new HashSet<string>(_inventory.Directories, StringComparer.OrdinalIgnoreCase).SetEquals(actual.Directories)
                || actual.Files.Length != _inventory.Files.Length)
                throw new SpaceClaimException("migration.target_tree_changed");
            var byPath = actual.Files.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
            foreach (InventoryFile expected in _inventory.Files)
                if (!byPath.TryGetValue(expected.RelativePath, out InventoryFile? found)
                    || found.Length != expected.Length || found.Sha256 != expected.Sha256
                    || found.CreatedUtc != expected.CreatedUtc || found.ModifiedUtc != expected.ModifiedUtc)
                    throw new SpaceClaimException("migration.target_tree_changed");
        }

        private async Task RequireSourceMainUnchanged(CancellationToken token)
        {
            if (_sourceDatabasePin is null || _sourceDatabasePin.Length != _sourceMainLength
                || await HashStream(_sourceDatabasePin, token).ConfigureAwait(false) != _sourceMainSha)
                throw new SpaceClaimException("migration.source_database_changed");
        }

        private static bool Excluded(string relative)
        {
            string database = SpaceDescriptorContract.DatabaseRelativePath;
            return relative.Equals(SpaceDescriptorContract.RelativeFileName, StringComparison.OrdinalIgnoreCase)
                || relative.Equals(SpaceCreationIntent.FileName, StringComparison.OrdinalIgnoreCase)
                || relative.Equals(database, StringComparison.OrdinalIgnoreCase)
                || new[] { "-wal", "-shm", "-journal" }.Any(suffix => relative.Equals(database + suffix, StringComparison.OrdinalIgnoreCase));
        }
        private static string[] Roles() => [SpaceDescriptorContract.DatabaseDirectory, SpaceDescriptorContract.LibraryDirectory,
            SpaceDescriptorContract.InboxDirectory, SpaceDescriptorContract.WorkDirectory, SpaceDescriptorContract.SoftwareDirectory,
            SpaceDescriptorContract.CacheDirectory, SpaceDescriptorContract.LogsDirectory];
        private static string DatabasePath(SpaceContext context) => Member(context, SpaceDescriptorContract.DatabaseRelativePath);
        private static string ParentRelative(string relative)
        { int index = relative.LastIndexOf('/'); return index >= 0 ? relative[..index] : ""; }
        private static string Member(SpaceContext context, string relative)
        {
            string path = Path.GetFullPath(Path.Combine(context.DataRoot.CanonicalPath, relative.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = Path.TrimEndingDirectorySeparator(context.DataRoot.CanonicalPath) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new SpaceClaimException("migration.relative_member_invalid");
            return path;
        }
        private IRootIdentityHandle RequireDirectory(SpaceContext context, string relative)
        {
            IRootIdentityHandle handle = _owner._resolver.Resolve(relative.Length == 0 ? context.DataRoot.CanonicalPath : Member(context, relative));
            if (!handle.Snapshot.AncestryVerified || (relative.Length == 0 ? handle.Snapshot.Identity != context.DataRoot.Identity
                : !handle.Snapshot.AncestorIdentities.Contains(context.DataRoot.Identity)))
            { handle.Dispose(); throw new SpaceClaimException("migration.directory_identity_changed"); }
            return handle;
        }
        private IRootIdentityHandle RequireCreatedDirectory(string relative)
        {
            if (_targetContext is null || !_createdDirectories.TryGetValue(relative, out RootIdentity? expected))
                throw new SpaceClaimException("migration.private_created_directory_required");
            IRootIdentityHandle handle = RequireDirectory(_targetContext, relative);
            if (handle.Snapshot.Identity != expected) { handle.Dispose(); throw new SpaceClaimException("migration.created_directory_changed"); }
            return handle;
        }
        private FileStream OpenReadPinned(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new SpaceClaimException("migration.regular_file_required");
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            try { Win32RootIdentityResolver.RequireExactRegularFile(stream, path); _trackedStreams.Add(stream); return stream; }
            catch { stream.Dispose(); throw; }
        }
        private static async Task<string> HashStream(FileStream stream, CancellationToken token)
        {
            long position = stream.Position;
            try { stream.Position = 0; return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)); }
            finally { stream.Position = position; }
        }
        private async Task<(long Length, string Sha)> Fingerprint(string path, CancellationToken token)
        { await using FileStream stream = OpenReadPinned(path); return (stream.Length, await HashStream(stream, token).ConfigureAwait(false)); }
        private void RequireClosedSource()
        {
            if (!_handedOff || !_hostClosed || _journal?.SourceHostClosed != true || _closed)
                throw new SpaceClaimException("migration.source_host_close_unconfirmed");
            _source.RequireRelocationOwner(this, handedOff: true);
        }

        private sealed class RelocationTarget(RelocationMaintenance owner) : IManagedSpaceRelocationTarget
        {
            private RelocationMaintenance Owner => owner;
            private readonly object _sync = new();
            private int _uses;
            private bool _closing;
            private TaskCompletionSource _drained = Completed();
            public bool IsClosed { get { lock (_sync) return _closing && _uses == 0; } }
            public Guid MigrationId => owner.MigrationId;
            public SpaceId SpaceId => owner.SourceContext.SpaceId;
            public SpaceContext SourceContext { get { RequireCountedUse(); return owner.SourceContext; } }
            public SpaceContext TargetContext { get { RequireCountedUse(); return owner._targetContext!; } }
            public string SourceDatabasePath { get { RequireCountedUse(); return DatabasePath(owner.SourceContext); } }
            public string OwnedStagedDatabasePath { get { RequireCountedUse(); return DatabasePath(owner._targetContext!); } }
            public IManagedSpaceMaintenanceUse RetainUse()
            {
                lock (_sync)
                {
                    if (_closing || _uses != 0 || owner._publishedNew) throw new SpaceClaimException("migration.target_use_unavailable");
                    owner.RequireClosedSource();
                    using (SpaceRegistryFile.Session locked = owner.RequireCurrent()) { }
                    _uses = 1; _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return new Use(this);
                }
            }
            public void RequireCountedUse()
            {
                lock (_sync)
                {
                    if (_uses != 1 || owner._closed || owner._targetContext is null || owner._publishedNew)
                        throw new SpaceClaimException("migration.live_target_use_required");
                    owner.RequireClosedSource();
                }
            }
            public async ValueTask DisposeAsync()
            {
                Task pending;
                lock (_sync) { _closing = true; pending = _drained.Task; }
                await pending.ConfigureAwait(false); // No abandonment; proof stays with maintenance.
                owner.UpdateReceipt();
            }
            private void Release()
            { lock (_sync) { _uses = 0; _drained.TrySetResult(); } }
            private static TaskCompletionSource Completed()
            { var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); result.SetResult(); return result; }
            private sealed class Use : IManagedSpaceMaintenanceUse
            {
                private RelocationTarget? _target;
                public Use(RelocationTarget target) { _target = target; MigrationId = target.MigrationId; }
                public Guid MigrationId { get; }
                public void EnsureActive()
                {
                    RelocationTarget live = _target ?? throw new ObjectDisposedException(nameof(IManagedSpaceMaintenanceUse));
                    live.RequireCountedUse();
                    using SpaceRegistryFile.Session locked = live.Owner.RequireCurrent();
                }
                public ValueTask DisposeAsync()
                { Interlocked.Exchange(ref _target, null)?.Release(); return ValueTask.CompletedTask; }
            }
        }
    }
}
