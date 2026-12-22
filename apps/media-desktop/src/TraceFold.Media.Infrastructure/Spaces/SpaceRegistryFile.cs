using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// No constructor I/O or default paths. Existing operations require a healthy
/// known namespace. EnsureAdmissionSession can create a genuinely missing owned
/// control plane with NotInitialized catalog; existing broken/unknown/schema1
/// namespaces are never defaulted, upgraded or repaired.
/// Each synchronous session holds ONE short lock; no await under that lock.
/// </summary>
internal sealed partial class SpaceRegistryFile(SpaceRegistryLocation location, ISpaceRootIdentityResolver resolver)
{
    internal const string RegistryFileName = "spaces-registry.json";
    internal const string LockFileName = "spaces-registry.lock";
    private static readonly TimeSpan DefaultLockContentionWindow =
        TimeSpan.FromSeconds(2);

    public Session OpenSession(CancellationToken cancellationToken = default) =>
        OpenSessionCore(admission: false, cancellationToken);

    public Session EnsureAdmissionSession(
        ICollection<string> knownOwnedPaths,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return OpenSessionCore(admission: true, cancellationToken);
        }
        catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found")
        {
            try { return BootstrapNamespace(knownOwnedPaths, WriterCatalogState.NotInitialized); }
            catch (SpaceClaimException race) when (race.Code == "space.bootstrap_namespace_already_exists")
            {
                // Only a completely published, strict known control plane can win.
                return OpenSessionCore(admission: true, cancellationToken);
            }
        }
    }

    public Session OpenAdmissionSession(
        CancellationToken cancellationToken = default,
        TimeSpan? lockContentionWindow = null) =>
        OpenSessionCore(admission: true, cancellationToken, lockContentionWindow);

    private Session OpenSessionCore(
        bool admission,
        CancellationToken cancellationToken = default,
        TimeSpan? lockContentionWindow = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireCurrentUserScope();

        IRootIdentityHandle guard = resolver.Resolve(location.NamespaceDirectory);
        FileStream? registryLock = null;
        try
        {
            if (!guard.Snapshot.AncestryVerified)
            {
                throw new SpaceClaimException("space.registry_namespace_identity_unknown");
            }

            string directory = guard.Snapshot.CanonicalPath;
            string lockPath = Path.Combine(directory, LockFileName);
            registryLock = OpenControlLock(
                lockPath,
                cancellationToken,
                lockContentionWindow ?? DefaultLockContentionWindow);
            string path = Path.Combine(directory, RegistryFileName);
            byte[] original = ReadFile(path, SpaceRegistryCodec.MaximumByteLength);
            SpaceRegistryV3Document? version3 = null;
            SpaceRegistryDocument document;
            using (JsonDocument envelope = JsonDocument.Parse(original))
            {
                bool isVersion3 = envelope.RootElement.TryGetProperty("schemaVersion", out JsonElement version)
                    && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int schema) && schema == 3;
                if (isVersion3)
                {
                    version3 = SpaceRegistryV3Codec.Deserialize(original);
                    document = version3.Registry;
                }
                else document = SpaceRegistryCodec.Deserialize(original);
            }
            if (document.UserScope != location.UserScope)
            {
                throw new SpaceClaimException("space.registry_user_scope");
            }

            if (!admission && document.CatalogState != WriterCatalogState.Initialized)
                throw new SpaceClaimException("space.catalog_not_initialized");
            if (!admission && document.WriterSessions.Any(s => s.Reference.Kind == WriterOwnerKind.Legacy
                || s.Phase == WriterRegistrationPhase.Creating || s.LeaseHeaderVersion != 1))
                throw new SpaceClaimException("space.managed_admission_bridge_pending");

            return new Session(guard, registryLock, document, original, version3);
        }
        catch
        {
            registryLock?.Dispose();
            guard.Dispose();
            throw;
        }
    }

    private static FileStream OpenControlLock(
        string lockPath,
        CancellationToken cancellationToken,
        TimeSpan contentionWindow)
    {
        if (contentionWindow <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(contentionWindow));
        }

        Stopwatch elapsed = Stopwatch.StartNew();
        int delayMilliseconds = 10;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireRegularFile(lockPath);
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException exception)
                when (IsControlLockContention(exception))
            {
                TimeSpan remaining = contentionWindow - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw;
                }

                int waitMilliseconds = (int)Math.Min(
                    delayMilliseconds,
                    Math.Max(1, remaining.TotalMilliseconds));
                if (cancellationToken.CanBeCanceled)
                {
                    if (cancellationToken.WaitHandle.WaitOne(
                        waitMilliseconds))
                    {
                        throw new OperationCanceledException(
                            cancellationToken);
                    }
                }
                else
                {
                    Thread.Sleep(waitMilliseconds);
                }

                delayMilliseconds = Math.Min(
                    delayMilliseconds * 2,
                    100);
            }
        }
    }

    private static bool IsControlLockContention(IOException exception) =>
        (exception.HResult & 0xFFFF) is 32 or 33;

    private void RequireCurrentUserScope()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("space.windows_claim_required");
        }

        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        if (user.User?.Value != location.UserScope)
        {
            throw new SpaceClaimException("space.registry_user_scope");
        }
    }

    public Session BootstrapCreationSession(ICollection<string> knownOwnedPaths) =>
        BootstrapNamespace(knownOwnedPaths, WriterCatalogState.Initialized);

    private Session BootstrapNamespace(ICollection<string> knownOwnedPaths, WriterCatalogState catalogState)
    {
        RequireCurrentUserScope();
        string requested = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.NamespaceDirectory));
        string parent = Path.GetDirectoryName(requested)
            ?? throw new SpaceClaimException("space.namespace_parent_required");
        string leaf = Path.GetFileName(requested);
        OwnedSpaceDirectory.RequireLeaf(leaf);
        using IRootIdentityHandle parentGuard = resolver.Resolve(parent);
        if (!parentGuard.Snapshot.AncestryVerified)
        {
            throw new SpaceClaimException("space.namespace_parent_unknown");
        }

        string directory = Path.Combine(parentGuard.Snapshot.CanonicalPath, leaf);
        _ = new UTF8Encoding(false, true).GetByteCount(directory);
        if (!OwnedSpaceDirectory.TryCreate(directory, knownOwnedPaths))
        {
            throw new SpaceClaimException("space.bootstrap_namespace_already_exists");
        }

        IRootIdentityHandle? guard = null;
        FileStream? registryLock = null;
        try
        {
            guard = resolver.Resolve(directory);
            if (!guard.Snapshot.AncestryVerified)
            {
                throw new SpaceClaimException("space.registry_namespace_identity_unknown");
            }

            directory = guard.Snapshot.CanonicalPath;
            string lockPath = Path.Combine(directory, LockFileName);
            registryLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            knownOwnedPaths.Add(lockPath);
            var document = new SpaceRegistryDocument(location.UserScope, 0, catalogState, [], []);
            byte[] original = SpaceRegistryCodec.Serialize(document);
            string pending = Path.Combine(directory, "initialize-" + Guid.NewGuid().ToString("N") + ".pending");
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                knownOwnedPaths.Add(pending);
                stream.Write(original);
                stream.Flush(flushToDisk: true);
            }

            string path = Path.Combine(directory, RegistryFileName);
            File.Move(pending, path, overwrite: false); // Same pinned directory, no overwrite/fallback.
            knownOwnedPaths.Add(path);
            return new Session(guard, registryLock, document, original);
        }
        catch
        {
            registryLock?.Dispose();
            guard?.Dispose();
            throw;
        }
    }

    internal static byte[] ReadFile(string path, int limit)
    {
        RequireRegularFile(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadStream(stream, limit);
    }

    internal static byte[] ReadStream(FileStream stream, int limit)
    {
        if (stream.Length > limit)
        {
            throw new InvalidDataException("space.file_too_large");
        }

        var bytes = new byte[limit + 1];
        int total = 0;
        while (total < bytes.Length)
        {
            int count = stream.Read(bytes, total, bytes.Length - total);
            if (count == 0)
            {
                break;
            }

            total += count;
        }

        return total <= limit ? bytes[..total] : throw new InvalidDataException("space.file_too_large");
    }

    private static void RequireRegularFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
        {
            throw new SpaceClaimException("space.metadata_not_regular_file");
        }
    }

    internal static byte[] LeaseHeader(RootClaimLeaseReference reference) =>
        Encoding.ASCII.GetBytes(string.Join('\n',
            "tracefold-root-claim-lease:1", reference.ClaimId.ToString("D"),
            reference.ProcessEpoch.ToString("D"), reference.SpaceId.ToString(),
            reference.RootIdentity.VolumeSerialNumber.ToString("X16"), reference.RootIdentity.FileId, ""));

    private static byte[] WriterLeaseHeader(WriterSessionRegistration registration)
    {
        WriterSessionReference reference = registration.Reference;
        if (registration.LeaseHeaderVersion == 1)
            return LeaseHeader(new RootClaimLeaseReference(reference.LeaseId, reference.ProcessEpoch,
                reference.ManagedSpaceId!.Value, registration.Roots[0].AnchorIdentity));
        string owner = reference.Kind == WriterOwnerKind.Legacy
            ? reference.LegacyOwnerInstanceId!.Value.Value.ToString("D") : reference.ManagedSpaceId!.Value.ToString();
        return Encoding.ASCII.GetBytes(string.Join('\n', "tracefold-writer-session-lease:2",
            reference.Kind.ToString(), owner, reference.ProcessEpoch.ToString("D"), reference.LeaseId.ToString("D"), ""));
    }

    internal static byte[] MaintenanceLeaseHeader(ManagedRelocationJournal journal) => Encoding.UTF8.GetBytes(string.Join('\n',
        "tracefold-managed-maintenance-lease:3", journal.Purpose.ToString(), journal.MigrationId.ToString("D"),
        journal.MaintenanceLeaseId.ToString("D"), journal.MaintenanceEpoch.ToString("D"), journal.Source.SpaceId.ToString(),
        journal.NamespaceIdentity.VolumeSerialNumber.ToString("X16"), journal.NamespaceIdentity.FileId,
        journal.Source.Identity.VolumeSerialNumber.ToString("X16"), journal.Source.Identity.FileId,
        journal.SourceWriter.Reference.LeaseId.ToString("D"), journal.SourceLeaseSha256,
        journal.TargetParentIdentity.VolumeSerialNumber.ToString("X16"), journal.TargetParentIdentity.FileId,
        string.Join('/', journal.TargetSuffix), journal.BaseGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture),
        journal.BaseRegistrySha256, ""));

    internal sealed partial class Session : IDisposable
    {
        private IRootIdentityHandle? _namespaceGuard;
        private readonly FileStream _registryLock;
        private readonly byte[] _original;
        private bool _publicationAttempted;

        public Session(IRootIdentityHandle guard, FileStream registryLock, SpaceRegistryDocument document, byte[] original,
            SpaceRegistryV3Document? version3 = null)
        {
            _namespaceGuard = guard;
            _registryLock = registryLock;
            Document = document;
            Version3 = version3;
            _original = original;
            DirectoryPath = guard.Snapshot.CanonicalPath;
            NamespaceIdentity = guard.Snapshot.Identity;
            NamespaceSnapshot = guard.Snapshot;
        }

        public SpaceRegistryDocument Document { get; }
        internal SpaceRegistryV3Document? Version3 { get; }
        internal bool PublicationAttempted => _publicationAttempted;
        internal string RegistryRawSha256 => SpaceDescriptorCodec.ComputeRawSha256(_original);
        public string DirectoryPath { get; }
        public RootIdentity NamespaceIdentity { get; }
        public RootIdentitySnapshot NamespaceSnapshot { get; }

        public IRootIdentityHandle DetachNamespaceGuard()
        {
            IRootIdentityHandle guard = _namespaceGuard
                ?? throw new InvalidOperationException("space.namespace_already_detached");
            _namespaceGuard = null;
            return guard;
        }

        public FileStream? OpenStaleLease(RootClaimLeaseReference reference)
        {
            string path = LeasePath(reference.ClaimId);
            RequireRegularFile(path); // Missing lease is Unknown, never stale by inference.
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33)
            {
                return null; // OS sharing/lock violation: preserve live claim.
            }

            try
            {
                if (!ReadStream(stream, 1024).AsSpan().SequenceEqual(LeaseHeader(reference)))
                {
                    throw new SpaceClaimException("space.lease_header_unknown");
                }

                return stream; // Keep exact known stale file locked until commit/end.
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public FileStream CreateLease(RootClaimLeaseReference reference, ICollection<string>? knownOwnedPaths = null)
        {
            string path = LeasePath(reference.ClaimId);
            var stream = new FileStream(path, FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None);
            try
            {
                knownOwnedPaths?.Add(path);
                stream.Write(LeaseHeader(reference));
                stream.Flush(flushToDisk: true);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw; // Preserve owned partial/orphan file; never delete unknown objects.
            }
        }

        public FileStream? OpenStaleWriterLease(WriterSessionRegistration registration)
        {
            string path = LeasePath(registration.Reference.LeaseId);
            RequireRegularFile(path);
            FileStream stream;
            try { stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33) { return null; }
            try
            {
                if (!ReadStream(stream, 1024).AsSpan().SequenceEqual(WriterLeaseHeader(registration)))
                    throw new SpaceClaimException("space.writer_lease_header_unknown");
                return stream; // Parent released only; NEVER permission to discard its roots.
            }
            catch { stream.Dispose(); throw; }
        }

        public FileStream CreateWriterLease(WriterSessionRegistration registration, ICollection<string>? knownOwnedPaths = null)
        {
            if (registration.LeaseHeaderVersion != 2) throw new ArgumentException("writer.new_lease_protocol");
            var stream = new FileStream(LeasePath(registration.Reference.LeaseId), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None);
            knownOwnedPaths?.Add(LeasePath(registration.Reference.LeaseId));
            try { stream.Write(WriterLeaseHeader(registration)); stream.Flush(flushToDisk: true); return stream; }
            catch { stream.Dispose(); throw; }
        }

        internal FileStream CreateMaintenanceLease(ManagedRelocationJournal journal, ICollection<string> knownOwnedPaths)
        {
            if (journal.NamespaceIdentity != NamespaceIdentity || Version3?.ActiveRelocation is not null)
                throw new SpaceClaimException("migration.maintenance_namespace_changed");
            byte[] header = MaintenanceLeaseHeader(journal);
            if (SpaceDescriptorCodec.ComputeRawSha256(header) != journal.MaintenanceLeaseSha256)
                throw new SpaceClaimException("migration.maintenance_header_hash");
            string path = MaintenancePath(journal);
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            knownOwnedPaths.Add(path);
            try { stream.Write(header); stream.Flush(flushToDisk: true); return stream; }
            catch { stream.Dispose(); throw; }
        }

        internal void RequireHeldRelocationLeases(ManagedRelocationJournal journal, FileStream source, FileStream maintenance)
        {
            if (journal.NamespaceIdentity != NamespaceIdentity)
                throw new SpaceClaimException("migration.namespace_identity_changed");
            RequireHeldStream(source, LeasePath(journal.SourceWriter.Reference.LeaseId),
                WriterLeaseHeader(journal.SourceWriter), journal.SourceLeaseSha256);
            RequireHeldStream(maintenance, MaintenancePath(journal),
                MaintenanceLeaseHeader(journal), journal.MaintenanceLeaseSha256);
        }

        internal void CommitRelocation(SpaceRegistryV3Document next, ManagedRelocationJournal journal,
            FileStream heldSource, FileStream heldMaintenance, ICollection<string>? knownOwnedPaths = null,
            RecoveryLeaseSet? recovery = null)
        {
            RequireHeldRelocationLeases(journal, heldSource, heldMaintenance);
            if (!next.Relocations.Any(item => item.MigrationId == journal.MigrationId && ReferenceEquals(item, journal))
                || next.Registry.UserScope != Document.UserScope || next.Registry.Generation != checked(Document.Generation + 1))
                throw new SpaceClaimException("migration.registry_transaction_binding");
            ManagedRelocationJournal? previous = Version3?.Relocations.SingleOrDefault(item => item.MigrationId == journal.MigrationId);
            if (previous?.Recovery is not null || journal.Recovery is not null)
            {
                if (recovery is null || previous?.Recovery is null || journal.Recovery != previous.Recovery)
                    throw new SpaceClaimException("migration.registered_recovery_resource_required");
                RequireRegisteredRecovery(recovery);
            }
            if (previous is null)
            {
                if (Version3?.ActiveRelocation is not null || journal.Checkpoint != ManagedSpaceRelocationCheckpoint.SourceReserved
                    || journal.BaseGeneration != Document.Generation || journal.BaseRegistrySha256 != RegistryRawSha256
                    || Document.WriterSessions.Count != 1
                    || Document.WriterSessions[0].Reference != journal.SourceWriter.Reference
                    || Document.WriterSessions[0].State != WriterSessionState.Active
                    || Document.WriterSessions[0].LeaseHeaderVersion != 2
                    || Document.WriterSessions[0].Phase != WriterRegistrationPhase.Registered
                    || Document.WriterSessions[0].Revision + 1 != journal.SourceWriter.Revision)
                    throw new SpaceClaimException("migration.compatible_source_only_required");
                WriterSessionRegistration originalSource = Document.WriterSessions[0];
                var closingSource = new WriterSessionRegistration(originalSource.Reference, WriterSessionState.Closing,
                    originalSource.Phase, checked(originalSource.Revision + 1), originalSource.LeaseHeaderVersion, originalSource.Roots);
                if (!SpaceRegistryV3Document.SameWriter(closingSource, journal.SourceWriter))
                    throw new SpaceClaimException("migration.source_snapshot_changed");
            }
            else if (previous.MaintenanceEpoch != journal.MaintenanceEpoch || previous.MaintenanceLeaseId != journal.MaintenanceLeaseId
                || previous.Source != journal.Source || !SpaceRegistryV3Document.SameWriter(previous.SourceWriter, journal.SourceWriter)
                || previous.BaseRegistrySha256 != journal.BaseRegistrySha256
                || previous.BaseGeneration != journal.BaseGeneration || previous.SourceLeaseSha256 != journal.SourceLeaseSha256
                || previous.MaintenanceLeaseSha256 != journal.MaintenanceLeaseSha256
                || previous.TargetParentIdentity != journal.TargetParentIdentity
                || previous.TargetParentPath != journal.TargetParentPath
                || !previous.TargetSuffix.SequenceEqual(journal.TargetSuffix, StringComparer.Ordinal))
                throw new SpaceClaimException("migration.transaction_identity_changed");
            if (previous is not null)
            {
                if (previous.PublicationUnknown
                    || previous.Checkpoint is (ManagedSpaceRelocationCheckpoint.Finalized or ManagedSpaceRelocationCheckpoint.Aborted)
                        && (recovery is null || journal.Checkpoint != previous.Checkpoint)
                    || previous.SourceHostClosed && !journal.SourceHostClosed
                    || previous.Target is not null && previous.Target != journal.Target
                    || (journal.Checkpoint != previous.Checkpoint
                        && journal.Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                        && (int)journal.Checkpoint != (int)previous.Checkpoint + 1))
                    throw new SpaceClaimException("migration.invalid_durable_transition");
                if (previous.Evidence.RetainedTargetArtifacts?.Any(artifact =>
                    journal.Evidence.RetainedTargetArtifacts?.Contains(artifact) != true) == true)
                    throw new SpaceClaimException("migration.retained_target_artifacts_cannot_shrink");
            }

            bool transferred = previous?.Checkpoint == ManagedSpaceRelocationCheckpoint.Reviewed
                && journal.Checkpoint == ManagedSpaceRelocationCheckpoint.OwnershipTransferred;
            if (!next.Registry.Ownerships.SequenceEqual(Document.Ownerships))
            {
                if (!transferred || journal.Target is null || next.Registry.Ownerships.Count != Document.Ownerships.Count
                    || !Document.Ownerships.Contains(journal.Source)
                    || !next.Registry.Ownerships.SequenceEqual(Document.Ownerships.Select(owner =>
                        owner == journal.Source ? journal.Target : owner)))
                    throw new SpaceClaimException("migration.explicit_ownership_transfer_required");
            }
            if (Version3 is not null && (Version3.RetiredRoots.Any(root => !next.RetiredRoots.Contains(root))
                || Version3.Relocations.Any(old => old.MigrationId != journal.MigrationId
                    && !next.Relocations.Contains(old))))
                throw new SpaceClaimException("migration.registry_history_cannot_shrink");
            PublishCore(next.Registry, SpaceRegistryV3Codec.Serialize(next), knownOwnedPaths);
        }

        private string MaintenancePath(ManagedRelocationJournal journal) =>
            Path.Combine(DirectoryPath, "maintenance-" + journal.MaintenanceLeaseId.ToString("N") + ".lease");

        internal void ReleaseRelocationFence(SpaceRegistryV3Document next, ManagedRelocationJournal released,
            FileStream source, FileStream maintenance, Action closeOwnedResources, ICollection<string> knownOwnedPaths)
        {
            ManagedRelocationJournal current = Version3?.ActiveRelocation
                ?? throw new SpaceClaimException("migration.active_fence_required");
            RequireHeldRelocationLeases(current, source, maintenance);
            if (current.MigrationId != released.MigrationId || !released.FenceReleased || !released.SourceHostClosed
                || current.Checkpoint is not (ManagedSpaceRelocationCheckpoint.Finalized or ManagedSpaceRelocationCheckpoint.Aborted)
                || !SpaceRegistryV3Codec.SerializeJournal(current.WithFenceReleased(), Document.UserScope).AsSpan()
                    .SequenceEqual(SpaceRegistryV3Codec.SerializeJournal(released, Document.UserScope))
                || !next.Registry.Ownerships.SequenceEqual(Document.Ownerships)
                || next.Registry.Generation != checked(Document.Generation + 1))
                throw new SpaceClaimException("migration.fence_release_binding");
            // Actual close is inside the short global registry session. No data I/O remains;
            // if any exact resource close is unknown, publication never removes the fence.
            var sourceHandle = source.SafeFileHandle;
            var maintenanceHandle = maintenance.SafeFileHandle;
            closeOwnedResources();
            if (!sourceHandle.IsClosed || !maintenanceHandle.IsClosed)
                throw new SpaceClaimException("migration.lease_release_unconfirmed");
            PublishCore(next.Registry, SpaceRegistryV3Codec.Serialize(next), knownOwnedPaths);
        }

        private static void RequireHeldStream(FileStream stream, string path, byte[] expected, string sha256)
        {
            if (!stream.CanRead || !stream.CanSeek || stream.SafeFileHandle.IsClosed || stream.SafeFileHandle.IsInvalid
                || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(stream.Name), Path.GetFullPath(path)))
                throw new SpaceClaimException("migration.exact_held_lease_required");
            long position = stream.Position;
            try
            {
                stream.Position = 0;
                byte[] actual = ReadStream(stream, 4096);
                if (!actual.AsSpan().SequenceEqual(expected) || SpaceDescriptorCodec.ComputeRawSha256(actual) != sha256)
                    throw new SpaceClaimException("migration.held_lease_header_changed");
            }
            finally { stream.Position = position; }
        }

        public void Commit(SpaceRegistryDocument next)
        {
            if (!next.Ownerships.SequenceEqual(Document.Ownerships))
            {
                throw new SpaceClaimException("space.claim_update_cannot_change_ownership");
            }

            CommitCore(next, null);
        }

        internal void CommitRename(
            SpaceRegistryDocument next,
            SpaceRootRegistration expected,
            SpaceRootRegistration renamed,
            ICollection<string>? knownOwnedPaths = null)
        {
            if (Version3?.ActiveRelocation is not null)
            {
                throw new SpaceClaimException(
                    "space.rename.migration_active");
            }

            SpaceRootRegistration[] expectedOwners =
                Document.Ownerships
                    .Select(owner => owner == expected
                        ? renamed
                        : owner)
                    .ToArray();
            if (expected == renamed
                || !Document.Ownerships.Contains(expected)
                || expected.SpaceId != renamed.SpaceId
                || expected.CanonicalPath != renamed.CanonicalPath
                || expected.Identity != renamed.Identity
                || expected.DescriptorSha256
                    == renamed.DescriptorSha256
                || next.Generation
                    != checked(Document.Generation + 1)
                || next.CatalogState != Document.CatalogState
                || !next.Ownerships.SequenceEqual(
                    expectedOwners)
                || !next.WriterSessions.SequenceEqual(
                    Document.WriterSessions)
                || !next.LiveClaims.SequenceEqual(
                    Document.LiveClaims))
            {
                throw new SpaceClaimException(
                    "space.rename.registry_transaction_binding");
            }

            CommitCore(next, knownOwnedPaths);
        }

        public void CommitNewRegistration(SpaceRegistryDocument next,
            SpaceRootRegistration registration, ICollection<string> knownOwnedPaths)
        {
            if (next.Ownerships.Count != Document.Ownerships.Count + 1
                || !next.Ownerships.Take(Document.Ownerships.Count).SequenceEqual(Document.Ownerships)
                || next.Ownerships[^1] != registration
                || next.LiveClaims.Count(c => c.SpaceId == registration.SpaceId
                    && c.RootIdentity == registration.Identity) != 1)
            {
                throw new SpaceClaimException("space.registration_must_append_one_owned_root_and_live_claim");
            }

            CommitCore(next, knownOwnedPaths);
        }

        public void CommitPromotion(SpaceRegistryDocument next, WriterSessionReference reference,
            long expectedRevision, int rootSlot, SpaceRootRegistration? addedOwner, ICollection<string> knownOwnedPaths)
        {
            WriterSessionRegistration before = Document.WriterSessions.Single(s => s.Reference == reference);
            WriterSessionRegistration after = next.WriterSessions.Single(s => s.Reference == reference);
            if (before.Revision != expectedRevision || after.Revision != checked(expectedRevision + 1)
                || before.State != WriterSessionState.Active || after.State != WriterSessionState.Active
                || before.LeaseHeaderVersion != 2 || after.LeaseHeaderVersion != 2
                || before.Roots.Count != after.Roots.Count || rootSlot < 0 || rootSlot >= before.Roots.Count
                || !before.Roots[rootSlot].IsProspective || after.Roots[rootSlot].IsProspective
                || before.Roots[rootSlot].Purpose != after.Roots[rootSlot].Purpose
                || before.Roots[rootSlot].OperationId != after.Roots[rootSlot].OperationId
                || before.Roots[rootSlot].OriginParentPath != after.Roots[rootSlot].OriginParentPath
                || before.Roots[rootSlot].OriginParentIdentity != after.Roots[rootSlot].OriginParentIdentity
                || next.CatalogState != Document.CatalogState
                || next.WriterSessions.Count != Document.WriterSessions.Count
                || before.Roots[rootSlot].AnchorIdentity == after.Roots[rootSlot].AnchorIdentity)
                throw new SpaceClaimException("writer.promotion_shape_or_revision");
            foreach (WriterSessionRegistration other in Document.WriterSessions.Where(s => s.Reference != reference))
            {
                WriterSessionRegistration? actual = next.WriterSessions.SingleOrDefault(s => s.Reference == other.Reference);
                if (actual is null || actual.Revision != other.Revision || actual.Phase != other.Phase
                    || actual.LeaseHeaderVersion != other.LeaseHeaderVersion || actual.Roots.Count != other.Roots.Count
                    || (actual.State != other.State && actual.State != WriterSessionState.CrashedUnconfirmed)
                    || actual.Roots.Where((root, i) => !SameRootReference(root, other.Roots[i])).Any())
                    throw new SpaceClaimException("writer.promotion_cannot_change_other_sessions");
            }
            for (int i = 0; i < before.Roots.Count; i++)
                if (i != rootSlot && !SameRootReference(before.Roots[i], after.Roots[i]))
                    throw new SpaceClaimException("writer.promotion_cannot_shrink_union");
            if (addedOwner is null)
            {
                bool legacy = reference.Kind == WriterOwnerKind.Legacy;
                bool managedOperation = reference.Kind == WriterOwnerKind.Managed
                    && before.Phase == WriterRegistrationPhase.Registered && rootSlot > 0
                    && before.Roots[rootSlot].Purpose != WriterRootPurpose.General;
                if (!next.Ownerships.SequenceEqual(Document.Ownerships) || (!legacy && !managedOperation)
                    || after.Phase != WriterRegistrationPhase.Registered)
                    throw new SpaceClaimException("writer.operation_promotion_cannot_change_ownership");
            }
            else if (reference.Kind != WriterOwnerKind.Managed || before.Phase != WriterRegistrationPhase.Creating
                || after.Phase != WriterRegistrationPhase.Initializing || addedOwner.SpaceId != reference.ManagedSpaceId
                || next.Ownerships.Count != Document.Ownerships.Count + 1
                || !next.Ownerships.Take(Document.Ownerships.Count).SequenceEqual(Document.Ownerships)
                || next.Ownerships[^1] != addedOwner || addedOwner.Identity != after.Roots[rootSlot].AnchorIdentity)
                throw new SpaceClaimException("writer.managed_promotion_must_append_exact_ownership");
            CommitCore(next, knownOwnedPaths);
        }

        private static bool SameRootReference(WriterRootRegistration first, WriterRootRegistration second) =>
            first.AnchorIdentity == second.AnchorIdentity && first.AnchorPath == second.AnchorPath
            && first.OriginParentPath == second.OriginParentPath && first.OriginParentIdentity == second.OriginParentIdentity
            && first.Purpose == second.Purpose && first.OperationId == second.OperationId
            && first.UnresolvedComponents.SequenceEqual(second.UnresolvedComponents, StringComparer.Ordinal);

        private void CommitCore(SpaceRegistryDocument next, ICollection<string>? knownOwnedPaths)
        {
            byte[] bytes = Version3 is null ? SpaceRegistryCodec.Serialize(next)
                : SpaceRegistryV3Codec.Serialize(new(next, Version3.Relocations, Version3.RetiredRoots));
            PublishCore(next, bytes, knownOwnedPaths);
        }

        private void PublishCore(SpaceRegistryDocument next, byte[] bytes, ICollection<string>? knownOwnedPaths)
        {
            if (_publicationAttempted || next.Generation != checked(Document.Generation + 1)
                || next.UserScope != Document.UserScope)
            {
                throw new SpaceClaimException("space.registry_generation_or_scope_changed");
            }

            string target = Path.Combine(DirectoryPath, RegistryFileName);
            if (!ReadFile(target, SpaceRegistryCodec.MaximumByteLength).AsSpan().SequenceEqual(_original))
            {
                throw new SpaceClaimException("space.registry_changed");
            }

            _publicationAttempted = true; // Never blindly retry a failed publication in this session.
            SpaceMetadataPublication.Publish(target, _original, bytes, knownOwnedPaths);
        }

        private string LeasePath(Guid claimId) =>
            Path.Combine(DirectoryPath, "claim-" + claimId.ToString("N") + ".lease");

        public void Dispose()
        {
            var failures = new List<Exception>();
            try { _registryLock.Dispose(); }
            catch (Exception exception) { failures.Add(exception); }
            try { _namespaceGuard?.Dispose(); }
            catch (Exception exception) { failures.Add(exception); }
            if (failures.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }
            if (failures.Count > 1)
            {
                throw new AggregateException("space.registry_session_cleanup_failed", failures);
            }
        }
    }
}
