using System.Collections.Frozen;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private sealed partial class RelocationRecovery
    {
        private async ValueTask<IManagedSpaceRelocationMaintenance> ResumeMaintenanceChild(
            ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
            => await Run<IManagedSpaceRelocationMaintenance>(async () =>
            {
                RequireMintedFacts(expected); RequireNoUses();
                if (_child is not null) return _child;
                if (_ownership != ManagedSpaceMaintenanceOwnership.Old || _actionCommitted
                    || _journal!.Checkpoint is ManagedSpaceRelocationCheckpoint.Aborted
                        or ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                        or ManagedSpaceRelocationCheckpoint.Activated or ManagedSpaceRelocationCheckpoint.Finalized)
                    throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "old_pretransfer_checkpoint_required");
                if (_journal.Checkpoint == ManagedSpaceRelocationCheckpoint.SourceDrained)
                    await CreateRecoveryTarget(token).ConfigureAwait(false);
                if (_journal.Checkpoint == ManagedSpaceRelocationCheckpoint.TargetCreated)
                {
                    await CaptureOldSourceSnapshot(token).ConfigureAwait(false);
                    SaveJournal(_journal.Advance(ManagedSpaceRelocationCheckpoint.SnapshotFixed));
                }
                if (_journal.Checkpoint != ManagedSpaceRelocationCheckpoint.SnapshotFixed)
                    throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "snapshot_fixed_child_required");
                await VerifyCheckpoint(token).ConfigureAwait(false);
                if (_target is null || _snapshotPath is null)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "owned_target_and_snapshot_required");
                RecoveryInventory source = await Inventory(_source!, false, token).ConfigureAwait(false);
                RecoveryInventory partial = await Inventory(_target, true, token).ConfigureAwait(false);
                RequirePartialInventory(source, partial);
                // Pin the real target database parent before permitting the DB
                // owner to derive its one canonical staged path from this data cap.
                RootIdentitySnapshot databaseParent = RequireTargetDatabaseParent();
                var data = new RecoveryData(this, _facts!, _snapshotPath, null);
                _data = data;
                UserDataRelocationRecoveryTargetResetEvidence reset;
                await using (IManagedSpaceRecoveryUse use = data.RetainUse())
                    reset = await verifier.ResetTargetFromOwnedSourceSnapshotAsync(use, data, _facts!, token).ConfigureAwait(false);
                await data.DisposeAsync().ConfigureAwait(false); _data = null;
                ManagedRelocationEvidence resetEvidence = _journal.Evidence.BindObservedMigrations(reset.AppliedMigrations);
                var artifacts = (_journal.Evidence.RetainedTargetArtifacts ?? []).ToList();
                if (reset.PreviousTargetBackupPath is not null)
                {
                    if (reset.PreviousTargetBackupLength is null || reset.PreviousTargetBackupSha256 is null)
                        throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "partial_database_receipt_incomplete");
                    string expectedBackup = Path.Combine(databaseParent.CanonicalPath, ".relocation-"
                        + selector.MigrationId.ToString("N") + "." + _epoch.ToString("N") + ".partial.backup");
                    if (!StringComparer.OrdinalIgnoreCase.Equals(reset.PreviousTargetBackupPath, expectedBackup))
                        throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "partial_database_path_changed");
                    var retained = await PinFingerprint(expectedBackup, token).ConfigureAwait(false);
                    if (retained.Length != reset.PreviousTargetBackupLength || retained.Sha != reset.PreviousTargetBackupSha256)
                        throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "partial_database_changed");
                    artifacts.Add(new(SpaceDescriptorContract.DatabaseDirectory + "/" + Path.GetFileName(expectedBackup), retained.Length, retained.Sha));
                    _known.Add(expectedBackup);
                }
                else if (reset.PreviousTargetBackupLength is not null || reset.PreviousTargetBackupSha256 is not null)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "partial_database_receipt_incomplete");
                var resetDatabase = await PinFingerprint(Database(_target), token).ConfigureAwait(false);
                if (resetDatabase.Length != reset.TargetDatabaseLength || resetDatabase.Sha != reset.TargetDatabaseSha256)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "reset_database_changed");
                SaveJournal(_journal.WithEvidence(resetEvidence with { RetainedTargetArtifacts = Array.AsReadOnly(artifacts.ToArray()) }));
                CloseTargetDatabasePins(); // Keep source/snapshot immutability pins while permitting target rebind.
                _child = new RecoveryMaintenanceChild(this, source);
                return _child;
            }, token).ConfigureAwait(false);

        private async Task CreateRecoveryTarget(CancellationToken token)
        {
            if (_journal!.TargetSuffix.Count != 1)
                throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "single_target_leaf_required");
            RecoveryInventory inventory = await Inventory(_source!, false, token).ConfigureAwait(false);
            var main = await PinFingerprint(Database(_source!), token).ConfigureAwait(false);
            using SpaceRegistryFile.Session locked = Current();
            var reserved = new WriterRootRegistration(_journal.TargetParentPath, _journal.TargetParentIdentity, _journal.TargetSuffix);
            WriterRootReservation candidate = owner.RequireFreshLeaf(reserved, _guards, locked.NamespaceSnapshot);
            foreach (SpaceRootRegistration registered in locked.Document.Ownerships.Concat(locked.Version3!.RetiredRoots))
            {
                RootIdentitySnapshot actual = owner.Resolve(registered.CanonicalPath, _guards);
                if (actual.Identity != registered.Identity || candidate.RelateTo(WriterRootReservation.Existing(actual)) != WriterRootRelation.Disjoint)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "new_target_overlaps_registered_root");
            }
            foreach (WriterRootRegistration used in _journal.SourceWriter.Roots)
                if (candidate.RelateTo(owner.RefreshRootReservation(used, _guards)) != WriterRootRelation.Disjoint)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "new_target_overlaps_source_union");
            string path = Path.Combine(candidate.Anchor.CanonicalPath, candidate.UnresolvedComponents.Single());
            token.ThrowIfCancellationRequested();
            if (!OwnedSpaceDirectory.TryCreate(path, _known))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "new_target_already_exists");
            _unregisteredTargetCreated = true;
            RootIdentitySnapshot root = owner.Resolve(path, _guards);
            owner.RequireDirectCreatedParent(root, candidate.Anchor.Identity, _guards);
            if (!root.AncestorIdentities.Contains(candidate.Anchor.Identity))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "new_target_parent_changed");
            foreach (string role in new[] { SpaceDescriptorContract.DatabaseDirectory, SpaceDescriptorContract.LibraryDirectory,
                SpaceDescriptorContract.InboxDirectory, SpaceDescriptorContract.WorkDirectory, SpaceDescriptorContract.SoftwareDirectory,
                SpaceDescriptorContract.CacheDirectory, SpaceDescriptorContract.LogsDirectory })
            {
                string rolePath = Path.Combine(root.CanonicalPath, role);
                if (!OwnedSpaceDirectory.TryCreate(rolePath, _known))
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "new_target_role_already_exists");
                RootIdentitySnapshot created = owner.Resolve(rolePath, _guards);
                owner.RequireDirectCreatedParent(created, root.Identity, _guards);
            }
            byte[] descriptor = SpaceRegistryFile.ReadFile(Path.Combine(_source!.DataRoot.CanonicalPath,
                SpaceDescriptorContract.RelativeFileName), SpaceDescriptorContract.MaximumByteLength);
            if (SpaceDescriptorCodec.ComputeRawSha256(descriptor) != _source.DescriptorSha256)
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_descriptor_changed");
            string descriptorPath = Path.Combine(root.CanonicalPath, SpaceDescriptorContract.RelativeFileName);
            using (var output = new FileStream(descriptorPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                _known.Add(descriptorPath); Win32RootIdentityResolver.RequireExactRegularFile(output, descriptorPath);
                output.Write(descriptor); output.Flush(flushToDisk: true);
            }
            _target = JsonRootClaimCoordinator.ReadContext(root);
            var initialization = new RootClaimLeaseReference(Guid.NewGuid(), owner._processEpoch, _source.SpaceId, root.Identity);
            SpaceCreationIntent.CreateIncomplete(root, initialization, _target.DescriptorSha256, _known);
            var target = new SpaceRootRegistration(_source.SpaceId, root.CanonicalPath, root.Identity, _target.DescriptorSha256);
            var evidence = _journal.Evidence with { InventorySha256 = inventory.Sha256, SourceMainLength = main.Length, SourceMainSha256 = main.Sha };
            try { PublishJournal(locked, _journal.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, target, evidence)); }
            finally { if (_journal.Target == target) _unregisteredTargetCreated = false; }
        }

        private void RequirePartialInventory(RecoveryInventory source, RecoveryInventory partial)
        {
            if (partial.Directories.Any(path => !source.Directories.Contains(path, StringComparer.OrdinalIgnoreCase)))
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "unknown_partial_target_directory");
            var originals = source.Files.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
            foreach (RecoveryInventoryFile file in partial.Files)
                if (!originals.TryGetValue(file.RelativePath, out RecoveryInventoryFile? expected)
                    || file.Length != expected.Length || file.Sha256 != expected.Sha256
                    || file.CreatedUtc != expected.CreatedUtc || file.ModifiedUtc != expected.ModifiedUtc)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "partial_target_file_is_not_a_verified_copy");
        }

        private void CloseTargetDatabasePins()
        {
            string target = Database(_target!);
            var failures = new List<Exception>();
            for (int index = _pins.Count - 1; index >= 0; index--)
                if (StringComparer.OrdinalIgnoreCase.Equals(_pins[index].Name, target))
                    try { _pins[index].Dispose(); _pins.RemoveAt(index); } catch (Exception error) { failures.Add(error); }
            ThrowOwnedOperationFailures(null, failures, "space.recovery.target_read_pin_close_unconfirmed");
        }

        private sealed class RecoveryMaintenanceChild : IManagedSpaceRelocationMaintenance
        {
            private readonly RelocationRecovery _parent;
            private readonly RecoveryInventory _inventory;
            private readonly ChildTarget _target;
            private ManagedSpaceOwnershipTransferFacts? _review;
            private bool _published;
            private bool _disposed;
            private ManagedSpaceRelocationCopyResult? _copy;
            public RecoveryMaintenanceChild(RelocationRecovery parent, RecoveryInventory inventory)
            { _parent = parent; _inventory = inventory; _target = new ChildTarget(this); }
            public bool HasUses => _target.HasUses;
            public bool TargetClosed => _target.IsClosed;
            public Guid MigrationId => _parent.selector.MigrationId;
            public SpaceContext SourceContext => _parent._source!;
            public ManagedSpaceMaintenancePurpose Purpose => ManagedSpaceMaintenancePurpose.Relocate;
            public long ExpectedRegistryGeneration => _parent._generation;
            public string ExpectedRegistryRawSha256 => _parent._raw;

            private void RequireLive()
            {
                if (_disposed || _parent._closed || !ReferenceEquals(_parent._child, this))
                    throw _parent.Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "private_maintenance_child_required");
                using SpaceRegistryFile.Session locked = _parent.Current();
            }
            public async ValueTask BeginAsync(CancellationToken token)
                => _ = await _parent.Run(() => { RequireLive(); token.ThrowIfCancellationRequested(); return Task.FromResult(true); }, token).ConfigureAwait(false);
            public ValueTask HandoffDrainedSourceAsync(CancellationToken token) => BeginAsync(token);
            public ValueTask ConfirmSourceHostClosedAsync(IRootClaimLease exactSource, CancellationToken token)
                => ValueTask.FromException(_parent.Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "recovery_source_already_handed_off"));
            public async ValueTask<IManagedSpaceRelocationTarget> CreateTargetAsync(CancellationToken token)
                => await _parent.Run(() => { RequireLive(); token.ThrowIfCancellationRequested();
                    return Task.FromResult<IManagedSpaceRelocationTarget>(_target); }, token).ConfigureAwait(false);

            public async ValueTask<ManagedSpaceRelocationCopyResult> CopyAndVerifyFilesAsync(CancellationToken token)
                => await _parent.Run(async () =>
                {
                    RequireLive(); _target.RequireUse();
                    RecoveryInventory partial = await _parent.Inventory(_parent._target!, true, token).ConfigureAwait(false);
                    _parent.RequirePartialInventory(_inventory, partial);
                    foreach (string directory in _inventory.Directories.OrderBy(path => path.Count(c => c == '/')).ThenBy(path => path, StringComparer.Ordinal))
                    {
                        token.ThrowIfCancellationRequested();
                        if (partial.Directories.Contains(directory, StringComparer.OrdinalIgnoreCase)) continue;
                        string path = Member(_parent._target!, directory);
                        using IRootIdentityHandle parent = RequireDirectory(Parent(directory));
                        if (!OwnedSpaceDirectory.TryCreate(path, _parent._known))
                            throw _parent.Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "copy_directory_already_exists");
                        using IRootIdentityHandle created = _parent.owner._resolver.Resolve(path);
                        if (!created.Snapshot.AncestryVerified || !created.Snapshot.AncestorIdentities.Contains(parent.Snapshot.Identity))
                            throw _parent.Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "copy_directory_changed");
                    }
                    foreach (RecoveryInventoryFile file in _inventory.Files)
                    {
                        token.ThrowIfCancellationRequested();
                        if (partial.Files.Any(item => StringComparer.OrdinalIgnoreCase.Equals(item.RelativePath, file.RelativePath))) continue;
                        using IRootIdentityHandle parent = RequireDirectory(Parent(file.RelativePath));
                        string sourcePath = Member(_parent._source!, file.RelativePath);
                        string targetPath = Member(_parent._target!, file.RelativePath);
                        using IRootIdentityHandle sourceParent = _parent.owner._resolver.Resolve(Path.GetDirectoryName(sourcePath)!);
                        if (!sourceParent.Snapshot.AncestryVerified || (sourceParent.Snapshot.Identity != SourceContext.DataRoot.Identity
                            && !sourceParent.Snapshot.AncestorIdentities.Contains(SourceContext.DataRoot.Identity)))
                            throw _parent.Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "source_payload_parent_changed");
                        await using FileStream input = _parent.OpenExactFile(sourcePath);
                        if (input.Length != file.Length || Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input, token).ConfigureAwait(false)) != file.Sha256)
                            throw _parent.Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_payload_changed");
                        input.Position = 0;
                        await using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                            131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
                        {
                            _parent._known.Add(targetPath); Win32RootIdentityResolver.RequireExactRegularFile(output, targetPath);
                            await input.CopyToAsync(output, token).ConfigureAwait(false);
                            await output.FlushAsync(token).ConfigureAwait(false); output.Flush(flushToDisk: true);
                            if (output.Length != file.Length) throw _parent.Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "copy_length_changed");
                        }
                        File.SetCreationTimeUtc(targetPath, file.CreatedUtc); File.SetLastWriteTimeUtc(targetPath, file.ModifiedUtc);
                        File.SetAttributes(targetPath, file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly
                            | FileAttributes.Archive | FileAttributes.NotContentIndexed));
                    }
                    await _parent.RequireMatchingTargetInventory(_inventory, _parent._target!, token).ConfigureAwait(false);
                    if ((await _parent.Inventory(SourceContext, false, token).ConfigureAwait(false)).Sha256 != _inventory.Sha256)
                        throw _parent.Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_inventory_changed");
                    var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (RecoveryInventoryFile file in _inventory.Files)
                    foreach (string role in new[] { SpaceDescriptorContract.InboxDirectory, SpaceDescriptorContract.LibraryDirectory, SpaceDescriptorContract.WorkDirectory })
                        if (file.RelativePath.StartsWith(role + "/", StringComparison.OrdinalIgnoreCase))
                            identities.Add(role + '\u001f' + file.RelativePath[(role.Length + 1)..]);
                    _copy = new(_inventory.Sha256, _inventory.Files.LongLength, _inventory.Files.Sum(item => item.Length),
                        Array.AsReadOnly(_parent._known.ToArray()), identities.ToFrozenSet(StringComparer.OrdinalIgnoreCase));
                    return _copy;
                }, token).ConfigureAwait(false);

            public async ValueTask<ManagedSpaceOwnershipTransferFacts> CreateReviewAsync(ManagedSpaceRelocationDatabaseFacts databaseFacts, CancellationToken token)
                => await _parent.Run(async () =>
                {
                    RequireLive(); databaseFacts.Validate();
                    if (!_target.IsClosed || _copy is null)
                        throw _parent.Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "closed_verified_child_target_required");
                    var actual = await _parent.PinFingerprint(Database(_parent._target!), token).ConfigureAwait(false);
                    var source = _parent._journal!.Evidence;
                    if (source.SourceDatabaseLength != databaseFacts.SourceDatabaseLength || source.SourceDatabaseSha256 != databaseFacts.SourceDatabaseSha256
                        || actual.Length != databaseFacts.TargetDatabaseLength || actual.Sha != databaseFacts.TargetDatabaseSha256)
                        throw _parent.Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "child_database_evidence_changed");
                    if (_parent._journal.Checkpoint == ManagedSpaceRelocationCheckpoint.SnapshotFixed)
                        _parent.SaveJournal(_parent._journal.Advance(ManagedSpaceRelocationCheckpoint.TargetVerified, evidence: source with
                        { TargetDatabaseLength = actual.Length, TargetDatabaseSha256 = actual.Sha,
                            AppliedMigrations = Array.AsReadOnly(databaseFacts.AppliedMigrations.ToArray()) }));
                    await _parent.VerifyCheckpoint(token).ConfigureAwait(false);
                    if (_parent._journal.Checkpoint == ManagedSpaceRelocationCheckpoint.TargetVerified)
                    {
                        var evidence = _parent._journal.Evidence with { ReviewInputRegistryGeneration = _parent._generation,
                            ReviewInputRegistrySha256 = _parent._raw, ReviewSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(databaseFacts))) };
                        _parent.SaveJournal(_parent._journal.Advance(ManagedSpaceRelocationCheckpoint.Reviewed, evidence: evidence));
                    }
                    var verified = await _parent.VerifyCheckpoint(token).ConfigureAwait(false);
                    _review = verified.TransferFacts ?? throw _parent.Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "child_review_missing");
                    return _review;
                }, token).ConfigureAwait(false);

            public async ValueTask<ManagedSpaceOwnershipTransferReceipt> PublishOwnershipAsync(ManagedSpaceOwnershipTransferFacts facts, CancellationToken token)
                => await _parent.Run(async () =>
                {
                    RequireLive();
                    if (_review is null || !SameReview(_review, facts) || !_target.IsClosed)
                        throw _parent.Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "minted_child_review_required");
                    var fresh = await _parent.VerifyCheckpoint(token).ConfigureAwait(false);
                    if (fresh.RegistryGeneration != facts.RegistryGeneration || fresh.RegistryRawSha256 != facts.RegistryRawSha256)
                        throw _parent.Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "child_review_stale");
                    using SpaceRegistryFile.Session locked = _parent.Current();
                    ManagedRelocationJournal journal = _parent._journal!;
                    var next = new SpaceRegistryDocument(locked.Document.UserScope, checked(locked.Document.Generation + 1),
                        locked.Document.CatalogState, locked.Document.Ownerships.Select(item => item == journal.Source ? journal.Target! : item), []);
                    try { _parent.PublishJournal(locked, journal.Advance(ManagedSpaceRelocationCheckpoint.OwnershipTransferred), next,
                        locked.Version3!.RetiredRoots.Append(journal.Source).Distinct()); }
                    finally { if (_parent._ownership == ManagedSpaceMaintenanceOwnership.New) { _published = true; _parent._actionCommitted = true; } }
                    return _parent.OwnershipReceipt();
                }, token).ConfigureAwait(false);

            public async ValueTask<IRootClaimLease> CreateTargetWriterLeaseAsync(CancellationToken token)
            {
                if (!_published || !_target.IsClosed || _disposed)
                    throw _parent.Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "published_child_target_required");
                var facts = await _parent.RevalidateAsync(token).ConfigureAwait(false);
                return await _parent.CreateCurrentOwnerWriterLeaseAsync(facts, token).ConfigureAwait(false);
            }
            public ValueTask ConfirmActivatedAsync(IRootClaimLease actualTarget, CancellationToken token) => _parent.ConfirmActivatedAsync(actualTarget, token);
            public ValueTask ConfirmUnactivatedTargetHostClosedAsync(IRootClaimLease exactTarget, CancellationToken token) => _parent.ConfirmUnactivatedHostClosedAsync(exactTarget, token);
            public ValueTask CompleteAsync(CancellationToken token) => _parent.CompleteAsync(token);
            public ManagedSpaceMaintenanceReceipt ReadReceipt()
            {
                ManagedSpaceRecoveryReceipt receipt = _parent.ReadReceipt();
                bool? released = _parent._held?.IsClosed;
                if (_parent._releaseAttempted && released != true) released = null;
                return new(MigrationId, receipt.Ownership, _parent._source, _parent._target, receipt.SourceHostClosed,
                    released, _target.IsClosed, receipt.TargetActivated, released, receipt.JournalFinalized,
                    receipt.KnownOwnedPaths, receipt.SourceHostClosed);
            }
            public async ValueTask DisposeAsync()
            { await _target.DisposeAsync().ConfigureAwait(false); _disposed = true; }

            private IRootIdentityHandle RequireDirectory(string relative)
            {
                IRootIdentityHandle handle = _parent.owner._resolver.Resolve(relative.Length == 0 ? _parent._target!.DataRoot.CanonicalPath
                    : Member(_parent._target!, relative));
                if (!handle.Snapshot.AncestryVerified || (relative.Length == 0 ? handle.Snapshot.Identity != _parent._target!.DataRoot.Identity
                    : !handle.Snapshot.AncestorIdentities.Contains(_parent._target!.DataRoot.Identity)))
                {
                    var primary = _parent.Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "child_directory_changed");
                    var cleanup = new List<Exception>(); DisposeCreationResource(handle, cleanup);
                    ThrowOwnedOperationFailures(primary, cleanup, "space.recovery.child_directory_cleanup_failed");
                    throw primary;
                }
                return handle;
            }
            private static string Parent(string relative) { int i = relative.LastIndexOf('/'); return i < 0 ? "" : relative[..i]; }
            private static bool SameReview(ManagedSpaceOwnershipTransferFacts expected, ManagedSpaceOwnershipTransferFacts actual)
                => expected.MigrationId == actual.MigrationId && expected.SpaceId == actual.SpaceId
                    && expected.MaintenanceEpoch == actual.MaintenanceEpoch
                    && expected.SourceRoot.Identity == actual.SourceRoot.Identity && expected.SourceRoot.CanonicalPath == actual.SourceRoot.CanonicalPath
                    && expected.TargetRoot.Identity == actual.TargetRoot.Identity && expected.TargetRoot.CanonicalPath == actual.TargetRoot.CanonicalPath
                    && expected.SourceDescriptorSha256 == actual.SourceDescriptorSha256 && expected.TargetDescriptorSha256 == actual.TargetDescriptorSha256
                    && expected.RegistryGeneration == actual.RegistryGeneration && expected.RegistryRawSha256 == actual.RegistryRawSha256
                    && expected.InventorySha256 == actual.InventorySha256 && expected.SourceDatabaseLength == actual.SourceDatabaseLength
                    && expected.SourceDatabaseSha256 == actual.SourceDatabaseSha256 && expected.TargetDatabaseLength == actual.TargetDatabaseLength
                    && expected.TargetDatabaseSha256 == actual.TargetDatabaseSha256
                    && expected.AppliedMigrations.SequenceEqual(actual.AppliedMigrations, StringComparer.Ordinal);
            private static string Member(SpaceContext context, string relative)
            {
                string path = Path.GetFullPath(Path.Combine(context.DataRoot.CanonicalPath, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!path.StartsWith(Path.TrimEndingDirectorySeparator(context.DataRoot.CanonicalPath) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)) throw new SpaceClaimException("migration.relative_member_invalid");
                return path;
            }

            private sealed class ChildTarget(RecoveryMaintenanceChild child) : IManagedSpaceRelocationTarget
            {
                private int _uses;
                private bool _closing;
                private TaskCompletionSource _drained = Completed();
                public bool HasUses { get { lock (child._parent._sync) return _uses != 0; } }
                public bool IsClosed { get { lock (child._parent._sync) return _closing && _uses == 0; } }
                public Guid MigrationId => child.MigrationId;
                public SpaceId SpaceId => child.SourceContext.SpaceId;
                public SpaceContext SourceContext { get { RequireUse(); return child._parent._source!; } }
                public SpaceContext TargetContext { get { RequireUse(); return child._parent._target!; } }
                public string SourceDatabasePath { get { RequireUse(); return Database(child.SourceContext); } }
                public string OwnedStagedDatabasePath { get { RequireUse(); return Database(child._parent._target!); } }
                public IManagedSpaceMaintenanceUse RetainUse()
                {
                    lock (child._parent._sync)
                    {
                        child.RequireLive();
                        if (_closing || _uses != 0 || child._published || child._parent._data?.HasUses == true)
                            throw child._parent.Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "child_use_unavailable");
                        _uses = 1; _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        return new ChildUse(this);
                    }
                }
                public void RequireUse()
                {
                    lock (child._parent._sync)
                    {
                        if (_uses != 1 || child._published || child._parent._closed)
                            throw child._parent.Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "live_child_use_required");
                        child._parent.RequireTargetDatabaseParent();
                        using SpaceRegistryFile.Session locked = child._parent.Current();
                    }
                }
                public async ValueTask DisposeAsync()
                { Task pending; lock (child._parent._sync) { _closing = true; pending = _drained.Task; } await pending.ConfigureAwait(false); }
                private void Release() { lock (child._parent._sync) { _uses = 0; _drained.TrySetResult(); } }
                private static TaskCompletionSource Completed()
                { var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); result.SetResult(); return result; }
                private sealed class ChildUse : IManagedSpaceMaintenanceUse
                {
                    private ChildTarget? _target;
                    public ChildUse(ChildTarget target) { _target = target; MigrationId = target.MigrationId; }
                    public Guid MigrationId { get; }
                    public void EnsureActive() => (_target ?? throw new ObjectDisposedException(nameof(ChildUse))).RequireUse();
                    public ValueTask DisposeAsync() { Interlocked.Exchange(ref _target, null)?.Release(); return ValueTask.CompletedTask; }
                }
            }
        }
    }
}
