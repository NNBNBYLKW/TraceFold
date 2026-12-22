using System.Security.Cryptography;
using System.Text.Json;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private sealed partial class RelocationRecovery
    {
        private sealed record RecoveryInventoryFile(string RelativePath, long Length, string Sha256,
            DateTime CreatedUtc, DateTime ModifiedUtc, FileAttributes Attributes);
        private sealed record RecoveryInventory(string[] Directories, RecoveryInventoryFile[] Files, string Sha256);

        public async ValueTask<IManagedSpaceRelocationRecoveryData> CreateDatabaseVerificationAccessAsync(
            ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
            => await Run<IManagedSpaceRelocationRecoveryData>(async () =>
            {
                RequireMintedFacts(expected);
                RequireNoUses();
                if (_writer is not null) throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "writer_already_issued");
                if (_data is not null) await _data.DisposeAsync().ConfigureAwait(false);
                _data = new RecoveryData(this, expected, _snapshotPath,
                    expected.RequiresOwnedTargetDatabase ? Database(_target!) : null);
                return _data;
            }, token).ConfigureAwait(false);

        private SpaceContext ObserveRoot(SpaceRootRegistration registration)
        {
            RootIdentitySnapshot root = owner.Resolve(registration.CanonicalPath, _guards);
            SpaceContext context = JsonRootClaimCoordinator.ReadContext(root);
            if (root.Identity != registration.Identity || context.SpaceId != registration.SpaceId
                || context.DescriptorSha256 != registration.DescriptorSha256
                || root.Identity == _held!.NamespaceIdentity || root.AncestorIdentities.Contains(_held.NamespaceIdentity)
                || _held.NamespaceSnapshot.AncestorIdentities.Contains(root.Identity))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "registered_root_changed");
            return context;
        }

        private string ResolveSnapshot(ManagedRelocationJournal journal, SpaceContext? target)
        {
            string name = journal.Evidence.SourceSnapshotRelativePath
                ?? throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_snapshot_reference_missing");
            if (name != ManagedRelocationJournal.SnapshotName(journal.MigrationId))
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_snapshot_name_changed");
            if (journal.Recovery?.ArtifactPath is string artifact)
            {
                RootIdentitySnapshot root = owner.Resolve(artifact, _guards);
                if (root.Identity != journal.Recovery.ArtifactIdentity
                    || !root.AncestorIdentities.Contains(_held!.NamespaceIdentity))
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "snapshot_artifact_root_changed");
                using IRootIdentityHandle parent = owner._resolver.Resolve(Path.GetDirectoryName(root.CanonicalPath)!);
                if (parent.Snapshot.Identity != _held.NamespaceIdentity)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "snapshot_artifact_parent_changed");
                return Path.Combine(root.CanonicalPath, name);
            }
            return target is null ? throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "snapshot_root_missing")
                : Path.Combine(target.DataRoot.CanonicalPath, name);
        }

        private static string Database(SpaceContext context) => Path.Combine(context.DataRoot.CanonicalPath,
            SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));

        private RootIdentitySnapshot RequireTargetDatabaseParent()
        {
            SpaceContext context = _target ?? throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "target_missing");
            string path = Path.Combine(context.DataRoot.CanonicalPath, SpaceDescriptorContract.DatabaseDirectory);
            RootIdentitySnapshot parent = owner.Resolve(path, _guards);
            if (!parent.AncestorIdentities.Contains(context.DataRoot.Identity)
                || !StringComparer.OrdinalIgnoreCase.Equals(parent.CanonicalPath, path))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "target_database_parent_changed");
            owner.RequireDirectCreatedParent(parent, context.DataRoot.Identity, _guards);
            return parent;
        }

        private FileStream PinFile(string path)
        {
            string parentPath = Path.GetDirectoryName(path)
                ?? throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "file_parent_missing");
            IRootIdentityHandle parent = owner._resolver.Resolve(parentPath);
            _guards.Add(parent);
            RootIdentitySnapshot actual = parent.Snapshot;
            bool insideSource = _source is not null && (actual.Identity == _source.DataRoot.Identity
                || actual.AncestorIdentities.Contains(_source.DataRoot.Identity));
            bool insideTarget = _target is not null && (actual.Identity == _target.DataRoot.Identity
                || actual.AncestorIdentities.Contains(_target.DataRoot.Identity));
            bool artifact = _journal?.Recovery?.ArtifactIdentity is RootIdentity artifactId && actual.Identity == artifactId
                && actual.AncestorIdentities.Contains(_held!.NamespaceIdentity);
            if (!actual.AncestryVerified || !(insideSource || insideTarget || artifact))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "file_parent_outside_held_roots");
            FileStream file = OpenExactFile(path);
            _pins.Add(file); return file;
        }

        private FileStream OpenExactFile(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "regular_file_required");
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            try
            {
                Win32RootIdentityResolver.RequireExactRegularFile(file, path);
                return file;
            }
            catch (Exception primary)
            {
                var cleanup = new List<Exception>(); DisposeCreationResource(file, cleanup);
                ThrowOwnedOperationFailures(primary, cleanup, "space.recovery.read_pin_cleanup_failed");
                throw;
            }
        }

        private async Task<(long Length, string Sha)> PinFingerprint(string path, CancellationToken token)
        {
            FileStream file = PinFile(path);
            return (file.Length, Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)));
        }

        private async Task<RecoveryInventory> Inventory(SpaceContext context, bool target, CancellationToken token)
        {
            var directories = new List<string>();
            var files = new List<RecoveryInventoryFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<string>(); pending.Push("");
            int entries = 0, characters = 0;
            while (pending.TryPop(out string? relative))
            {
                token.ThrowIfCancellationRequested();
                if (relative.Count(c => c == '/') > 128) throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "inventory_depth_limit");
                string directory = relative.Length == 0 ? context.DataRoot.CanonicalPath
                    : Path.Combine(context.DataRoot.CanonicalPath, relative.Replace('/', Path.DirectorySeparatorChar));
                using IRootIdentityHandle handle = owner._resolver.Resolve(directory);
                if (!handle.Snapshot.AncestryVerified || (relative.Length == 0 ? handle.Snapshot.Identity != context.DataRoot.Identity
                    : !handle.Snapshot.AncestorIdentities.Contains(context.DataRoot.Identity)))
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "inventory_directory_changed");
                foreach (string path in Directory.EnumerateFileSystemEntries(handle.Snapshot.CanonicalPath, "*",
                    new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 }))
                {
                    token.ThrowIfCancellationRequested();
                    string member = Path.GetRelativePath(context.DataRoot.CanonicalPath, path).Replace('\\', '/');
                    _ = new System.Text.UTF8Encoding(false, true).GetByteCount(member);
                    if (++entries > 100_000 || (characters = checked(characters + member.Length)) > 16 * 1024 * 1024
                        || !seen.Add(member)) throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "inventory_limit_or_collision");
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "inventory_reparse");
                    if ((attributes & FileAttributes.Directory) != 0) { directories.Add(member); pending.Push(member); continue; }
                    string database = SpaceDescriptorContract.DatabaseRelativePath;
                    if (member.Equals(SpaceDescriptorContract.RelativeFileName, StringComparison.OrdinalIgnoreCase)
                        || member.Equals(SpaceCreationIntent.FileName, StringComparison.OrdinalIgnoreCase)
                        || member.Equals(database, StringComparison.OrdinalIgnoreCase)
                        || new[] { "-wal", "-shm", "-journal" }.Any(suffix => member.Equals(database + suffix, StringComparison.OrdinalIgnoreCase))
                        || target && member == ManagedRelocationJournal.SnapshotName(selector.MigrationId)) continue;
                    // The current directory handle remains pinned through this
                    // file's fully awaited read. Do not retain one native handle
                    // per inventory member until the whole migration ends.
                    await using FileStream file = OpenExactFile(path);
                    var info = new FileInfo(path); info.Refresh();
                    string sha = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
                    ManagedRelocationTargetArtifact? artifact = target ? _journal?.Evidence.RetainedTargetArtifacts?
                        .SingleOrDefault(item => StringComparer.OrdinalIgnoreCase.Equals(item.RelativePath, member)) : null;
                    if (artifact is not null)
                    {
                        if (file.Length != artifact.Length || sha != artifact.Sha256)
                            throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "retained_target_artifact_changed");
                        continue; // Only this exact, re-read journaled artifact is excluded from formal payload.
                    }
                    files.Add(new(member, file.Length, sha, info.CreationTimeUtc, info.LastWriteTimeUtc, info.Attributes));
                }
            }
            string[] orderedDirectories = directories.Order(StringComparer.Ordinal).ToArray();
            RecoveryInventoryFile[] orderedFiles = files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                { Directories = orderedDirectories, Files = orderedFiles })));
            return new(orderedDirectories, orderedFiles, hash);
        }

        private async Task RequireMatchingTargetInventory(RecoveryInventory source, SpaceContext target, CancellationToken token)
        {
            RecoveryInventory actual = await Inventory(target, true, token).ConfigureAwait(false);
            if (!new HashSet<string>(source.Directories, StringComparer.OrdinalIgnoreCase).SetEquals(actual.Directories)
                || source.Files.Length != actual.Files.Length)
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "target_inventory_shape_changed");
            var files = actual.Files.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
            foreach (RecoveryInventoryFile expected in source.Files)
                if (!files.TryGetValue(expected.RelativePath, out RecoveryInventoryFile? found)
                    || found.Length != expected.Length || found.Sha256 != expected.Sha256
                    || found.CreatedUtc != expected.CreatedUtc || found.ModifiedUtc != expected.ModifiedUtc)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "target_inventory_changed");
        }

        private static void RequireEvidence(UserDataRelocationRecoveryDatabaseEvidence actual, ManagedSpaceRelocationRecoveryFacts expected)
        {
            if (actual.SourceSnapshotLength != expected.SourceDatabaseLength || actual.SourceSnapshotSha256 != expected.SourceDatabaseSha256
                || actual.TargetDatabaseLength != expected.TargetDatabaseLength || actual.TargetDatabaseSha256 != expected.TargetDatabaseSha256
                || !actual.AppliedMigrations.SequenceEqual(expected.AppliedMigrations, StringComparer.Ordinal))
                throw new InvalidDataException(ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        private void RequireNoUses()
        { lock (_sync) if (_data?.HasUses == true || _child?.HasUses == true)
            throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "recovery_use_not_joined"); }

        private sealed class RecoveryData(RelocationRecovery receiver, ManagedSpaceRelocationRecoveryFacts facts,
            string? snapshotPath, string? targetPath) : IManagedSpaceRelocationRecoveryData
        {
            private bool _closing;
            private int _uses;
            private TaskCompletionSource _drained = Completed();
            public bool HasUses { get { lock (receiver._sync) return _uses != 0; } }
            public Guid MigrationId => facts.MigrationId;
            public Guid RecoveryEpoch => facts.RecoveryEpoch;
            public ManagedSpaceMaintenanceOwnership Ownership { get { Ensure(); return facts.Ownership; } }
            public ManagedSpaceRelocationCheckpoint Checkpoint { get { Ensure(); return facts.Checkpoint; } }
            public bool SourceHostClosed { get { Ensure(); return facts.SourceHostClosed == true; } }
            public SpaceContext SourceContext { get { Ensure(); return receiver._source!; } }
            public SpaceContext? TargetContext { get { Ensure(); return receiver._target; } }
            public string SourceMainDatabasePath { get { Ensure(); return Database(receiver._source!); } }
            public string? OwnedSourceSnapshotPath { get { Ensure(); return snapshotPath; } }
            public string? OwnedTargetDatabasePath { get { Ensure(); return targetPath; } }

            public IManagedSpaceRecoveryUse RetainUse()
            {
                lock (receiver._sync)
                {
                    if (_closing || _uses != 0 || receiver._closed || receiver._child?.HasUses == true
                        || !ReferenceEquals(receiver._data, this))
                        throw receiver.Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "private_recovery_data_closed");
                    using (SpaceRegistryFile.Session locked = receiver.Current()) { }
                    _uses = 1; _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return new RecoveryUse(this);
                }
            }
            private void Ensure()
            {
                lock (receiver._sync)
                {
                    if (_uses != 1 || receiver._closed || !ReferenceEquals(receiver._data, this))
                        throw receiver.Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "private_recovery_use_required");
                    using SpaceRegistryFile.Session locked = receiver.Current();
                }
            }
            public async ValueTask DisposeAsync()
            {
                Task pending;
                lock (receiver._sync) { _closing = true; pending = _drained.Task; }
                await pending.ConfigureAwait(false); // Never abandon an active SQLite/metadata use.
            }
            private void Release() { lock (receiver._sync) { _uses = 0; _drained.TrySetResult(); } }
            private static TaskCompletionSource Completed()
            { var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); result.SetResult(); return result; }
            private sealed class RecoveryUse : IManagedSpaceRecoveryUse
            {
                private RecoveryData? _data;
                public RecoveryUse(RecoveryData data)
                { _data = data; MigrationId = data.MigrationId; RecoveryEpoch = data.RecoveryEpoch; }
                public Guid MigrationId { get; }
                public Guid RecoveryEpoch { get; }
                public void EnsureActive() => (_data ?? throw new ObjectDisposedException(nameof(RecoveryUse))).Ensure();
                public ValueTask DisposeAsync() { Interlocked.Exchange(ref _data, null)?.Release(); return ValueTask.CompletedTask; }
            }
        }
    }
}
