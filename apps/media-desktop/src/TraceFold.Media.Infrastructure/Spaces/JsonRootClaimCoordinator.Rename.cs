using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Filesystem;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
    : IManagedSpaceRenamer
{
    public ValueTask<ManagedSpaceRenamePreview>
        PreviewRenameAsync(
            SpaceId currentSpaceId,
            SpaceId targetSpaceId,
            string newDisplayName,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using SpaceRegistryFile.Session session =
                _registry.OpenAdmissionSession(
                    cancellationToken);
            SpaceRootRegistration owner =
                RequireRenameHostAndTarget(
                    session,
                    currentSpaceId,
                    targetSpaceId);
            string intentPath =
                ManagedSpaceRenameIntent.PathFor(
                    session.DirectoryPath,
                    targetSpaceId);
            if (File.Exists(intentPath))
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.recovery_required");
            }

            using IRootIdentityHandle rootGuard =
                ResolveRenameRoot(owner);
            using FileStream databaseGuard =
                AcquireTargetDatabaseForRename(
                    rootGuard.Snapshot);
            RenameTargetObservation observation =
                ObserveReadyRenameTarget(
                    session,
                    owner,
                    rootGuard.Snapshot,
                    cancellationToken);
            var renamedDescriptor =
                new SpaceDescriptor(
                    targetSpaceId,
                    newDisplayName);
            byte[] renamedBytes =
                SpaceDescriptorCodec.Serialize(
                    renamedDescriptor);
            string renamedDigest =
                SpaceDescriptorCodec.ComputeRawSha256(
                    renamedBytes);
            if (renamedDigest
                == observation.Context.DescriptorSha256)
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.unchanged");
            }
            byte[] renamedJournal =
                SpaceCreationIntent.CreateReadyBytes(
                    observation.InitializerReference,
                    renamedDigest);
            Guid operationId = Guid.NewGuid();
            return ValueTask.FromResult(
                new ManagedSpaceRenamePreview(
                    operationId,
                    currentSpaceId,
                    targetSpaceId,
                    observation.Context.Descriptor
                        .DisplayName,
                    renamedDescriptor.DisplayName,
                    observation.Root.CanonicalPath,
                    observation.Root.Identity,
                    observation.Context.DescriptorSha256,
                    renamedDigest,
                    observation.JournalSha256,
                    session.Document.Generation,
                    session.RegistryRawSha256,
                    CanApply: true,
                    ReasonCode:
                        "space.rename.preview_ready"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ManagedSpaceRenameException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw RenameFailure(
                exception,
                "space.rename.preview_failed");
        }
    }

    public ValueTask<ManagedSpaceRenameResult>
        RenameAsync(
            ManagedSpaceRenameRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using SpaceRegistryFile.Session session =
                _registry.OpenAdmissionSession(
                    cancellationToken);
            SpaceRootRegistration owner =
                RequireRenameHostAndTarget(
                    session,
                    request.CurrentSpaceId,
                    request.TargetSpaceId);
            if (request.OperationId == Guid.Empty
                || request.ExpectedRegistryGeneration
                    != session.Document.Generation
                || !StringComparer.Ordinal.Equals(
                    request.ExpectedRegistrySha256,
                    session.RegistryRawSha256))
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.preview_stale");
            }

            string intentPath =
                ManagedSpaceRenameIntent.PathFor(
                    session.DirectoryPath,
                    request.TargetSpaceId);
            if (File.Exists(intentPath))
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.recovery_required");
            }

            using IRootIdentityHandle rootGuard =
                ResolveRenameRoot(owner);
            using FileStream databaseGuard =
                AcquireTargetDatabaseForRename(
                    rootGuard.Snapshot);
            RenameTargetObservation observation =
                ObserveReadyRenameTarget(
                    session,
                    owner,
                    rootGuard.Snapshot,
                    cancellationToken);
            ValidateRenameRequest(
                request,
                observation);
            var renamedDescriptor =
                new SpaceDescriptor(
                    request.TargetSpaceId,
                    request.NewDisplayName);
            byte[] renamedBytes =
                SpaceDescriptorCodec.Serialize(
                    renamedDescriptor);
            string renamedDigest =
                SpaceDescriptorCodec.ComputeRawSha256(
                    renamedBytes);
            if (renamedDigest
                    != request.ExpectedNewDescriptorSha256
                || renamedDigest
                    == observation.Context.DescriptorSha256)
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.preview_digest_mismatch");
            }

            byte[] renamedJournal =
                SpaceCreationIntent.CreateReadyBytes(
                    observation.InitializerReference,
                    renamedDigest);
            ManagedSpaceRenameIntent intent =
                ManagedSpaceRenameIntent.Create(
                    request.OperationId,
                    request.CurrentSpaceId,
                    request.TargetSpaceId,
                    observation.Root.CanonicalPath,
                    observation.Root.Identity,
                    observation.Context.Descriptor
                        .DisplayName,
                    renamedDescriptor.DisplayName,
                    observation.DescriptorBytes,
                    renamedBytes,
                    observation.JournalBytes,
                    renamedJournal,
                    session.Document.Generation,
                    session.RegistryRawSha256);
            intent.WriteCreateNew(intentPath);
            return ValueTask.FromResult(
                ResumeRenameLocked(
                    session,
                    owner,
                    rootGuard.Snapshot,
                    intent));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ManagedSpaceRenameException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw RenameFailure(
                exception,
                "space.rename.failed");
        }
    }

    public ValueTask<ManagedSpaceRenameRecoveryPreview?>
        PreviewRecoveryAsync(
            SpaceId currentSpaceId,
            SpaceId targetSpaceId,
            Guid operationId,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using SpaceRegistryFile.Session session =
                _registry.OpenAdmissionSession(
                    cancellationToken);
            SpaceRootRegistration owner =
                RequireRenameHostAndTarget(
                    session,
                    currentSpaceId,
                    targetSpaceId);
            string intentPath =
                ManagedSpaceRenameIntent.PathFor(
                    session.DirectoryPath,
                    targetSpaceId);
            ManagedSpaceRenameIntent? intent =
                ManagedSpaceRenameIntent.TryReadSnapshot(
                    intentPath,
                    out string intentSha256);
            if (intent is null)
            {
                return ValueTask.FromResult<
                    ManagedSpaceRenameRecoveryPreview?>(null);
            }
            if (operationId == Guid.Empty
                || intent.OperationId != operationId
                || intent.TargetSpaceId != targetSpaceId)
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.recovery_identity_mismatch");
            }
            if (intent.InitiatingSpaceId != currentSpaceId)
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.recovery_initiating_space_required");
            }

            using IRootIdentityHandle rootGuard =
                ResolveRenameRoot(owner);
            using FileStream databaseGuard =
                AcquireTargetDatabaseForRename(
                    rootGuard.Snapshot);
            RenameIntentFileState state =
                ObserveIntentState(
                    session,
                    owner,
                    rootGuard.Snapshot,
                    intent);
            return ValueTask.FromResult<
                ManagedSpaceRenameRecoveryPreview?>(
                new ManagedSpaceRenameRecoveryPreview(
                    intent.OperationId,
                    currentSpaceId,
                    targetSpaceId,
                    intent.OldDisplayName,
                    intent.NewDisplayName,
                    intent.CanonicalRoot,
                    intent.RootIdentity,
                    intent.OldDescriptorSha256,
                    intent.NewDescriptorSha256,
                    intentSha256,
                    session.Document.Generation,
                    session.RegistryRawSha256,
                    state.Code,
                    state.CanRecover));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ManagedSpaceRenameException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw RenameFailure(
                exception,
                "space.rename.recovery_preview_failed");
        }
    }

    public ValueTask<ManagedSpaceRenameResult>
        RecoverAsync(
            ManagedSpaceRenameRecoveryRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using SpaceRegistryFile.Session session =
                _registry.OpenAdmissionSession(
                    cancellationToken);
            SpaceRootRegistration owner =
                RequireRenameHostAndTarget(
                    session,
                    request.CurrentSpaceId,
                    request.TargetSpaceId);
            string intentPath =
                ManagedSpaceRenameIntent.PathFor(
                    session.DirectoryPath,
                    request.TargetSpaceId);
            ManagedSpaceRenameIntent? intent =
                ManagedSpaceRenameIntent.TryReadSnapshot(
                    intentPath,
                    out string intentSha256);
            if (intent is null)
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.recovery_missing");
            }
            ValidateRecoveryRequest(
                request,
                intent,
                intentSha256,
                session);

            using IRootIdentityHandle rootGuard =
                ResolveRenameRoot(owner);
            using FileStream databaseGuard =
                AcquireTargetDatabaseForRename(
                    rootGuard.Snapshot);
            return ValueTask.FromResult(
                ResumeRenameLocked(
                    session,
                    owner,
                    rootGuard.Snapshot,
                    intent));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ManagedSpaceRenameException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw RenameFailure(
                exception,
                "space.rename.recovery_failed");
        }
    }

    private static void ValidateRecoveryRequest(
        ManagedSpaceRenameRecoveryRequest request,
        ManagedSpaceRenameIntent intent,
        string intentSha256,
        SpaceRegistryFile.Session session)
    {
        if (request.OperationId == Guid.Empty
            || request.CurrentSpaceId != intent.InitiatingSpaceId
            || request.TargetSpaceId != intent.TargetSpaceId
            || request.OperationId != intent.OperationId
            || !StringComparer.OrdinalIgnoreCase.Equals(
                request.ExpectedCanonicalRoot,
                intent.CanonicalRoot)
            || request.ExpectedRootIdentity
                != intent.RootIdentity
            || !StringComparer.Ordinal.Equals(
                request.ExpectedOldDescriptorSha256,
                intent.OldDescriptorSha256)
            || !StringComparer.Ordinal.Equals(
                request.ExpectedNewDescriptorSha256,
                intent.NewDescriptorSha256)
            || !StringComparer.Ordinal.Equals(
                request.ExpectedIntentSha256,
                intentSha256))
        {
            throw new ManagedSpaceRenameException(
                "space.rename.recovery_identity_mismatch");
        }
        if (request.ExpectedRegistryGeneration
                != session.Document.Generation
            || !StringComparer.Ordinal.Equals(
                request.ExpectedRegistrySha256,
                session.RegistryRawSha256))
        {
            throw new ManagedSpaceRenameException(
                "space.rename.recovery_preview_stale");
        }
    }

    private static bool HasRenameIntentForTarget(
        SpaceRegistryFile.Session session,
        SpaceId targetSpaceId) =>
        File.Exists(
            ManagedSpaceRenameIntent.PathFor(
                session.DirectoryPath,
                targetSpaceId));

    private static bool HasRecoverableRenameIntent(
        SpaceRegistryFile.Session session,
        SpaceRootRegistration owner,
        RootIdentitySnapshot root)
    {
        try
        {
            ManagedSpaceRenameIntent? intent =
                ManagedSpaceRenameIntent.TryRead(
                    ManagedSpaceRenameIntent.PathFor(
                        session.DirectoryPath,
                        owner.SpaceId));
            return intent is not null
                && intent.TargetSpaceId
                    == owner.SpaceId
                && ObserveIntentState(
                    session,
                    owner,
                    root,
                    intent).CanRecover;
        }
        catch
        {
            return false;
        }
    }

    private static SpaceRootRegistration
        RequireRenameHostAndTarget(
            SpaceRegistryFile.Session session,
            SpaceId currentSpaceId,
            SpaceId targetSpaceId)
    {
        if (!currentSpaceId.IsAssigned
            || !targetSpaceId.IsAssigned)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.assigned_ids_required");
        }
        if (currentSpaceId == targetSpaceId)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.same_space");
        }
        if (session.Document.CatalogState
            != WriterCatalogState.Initialized)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.registry_not_ready");
        }
        bool currentWriter =
            session.Document.WriterSessions.Any(writer =>
                writer.Reference.Kind
                    == WriterOwnerKind.Managed
                && writer.Reference.ManagedSpaceId
                    == currentSpaceId
                && writer.Phase
                    == WriterRegistrationPhase.Registered
                && writer.State
                    == WriterSessionState.Active
                && writer.LeaseHeaderVersion == 2);
        if (!currentWriter)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.current_managed_host_required");
        }
        if (session.Document.WriterSessions.Any(writer =>
                writer.Reference.Kind
                    == WriterOwnerKind.Managed
                && writer.Reference.ManagedSpaceId
                    == targetSpaceId))
        {
            throw new ManagedSpaceRenameException(
                "space.rename.target_active");
        }
        if (session.Version3?.ActiveRelocation is not null)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.migration_active");
        }
        SpaceRootRegistration? owner =
            session.Document.Ownerships.SingleOrDefault(
                item => item.SpaceId == targetSpaceId);
        return owner
            ?? throw new ManagedSpaceRenameException(
                "space.rename.target_missing");
    }

    private IRootIdentityHandle ResolveRenameRoot(
        SpaceRootRegistration owner)
    {
        IRootIdentityHandle guard =
            _resolver.Resolve(owner.CanonicalPath);
        RootIdentitySnapshot root = guard.Snapshot;
        if (!root.AncestryVerified
            || root.Identity != owner.Identity
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(
                    root.CanonicalPath),
                Path.TrimEndingDirectorySeparator(
                    owner.CanonicalPath)))
        {
            guard.Dispose();
            throw new ManagedSpaceRenameException(
                "space.rename.root_identity_changed");
        }
        return guard;
    }

    private static FileStream
        AcquireTargetDatabaseForRename(
            RootIdentitySnapshot root)
    {
        string databasePath = Path.Combine(
            root.CanonicalPath,
            SpaceDescriptorContract.DatabaseRelativePath
                .Replace(
                    '/',
                    Path.DirectorySeparatorChar));
        ControlledReparseGuard.RejectPath(
            root.CanonicalPath,
            databasePath,
            includeCandidate: true);
        try
        {
            var stream = new FileStream(
                databasePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.None);
            if (stream.Length == 0)
            {
                stream.Dispose();
                throw new ManagedSpaceRenameException(
                    "space.rename.database_empty");
            }
            return stream;
        }
        catch (IOException exception)
            when ((exception.HResult & 0xffff)
                is 32 or 33)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.target_active",
                exception);
        }
        catch (FileNotFoundException exception)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.database_missing",
                exception);
        }
    }

    private static RenameTargetObservation
        ObserveReadyRenameTarget(
            SpaceRegistryFile.Session session,
            SpaceRootRegistration owner,
            RootIdentitySnapshot root,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string descriptorPath = Path.Combine(
            root.CanonicalPath,
            SpaceDescriptorContract.RelativeFileName);
        byte[] firstBytes =
            SpaceRegistryFile.ReadFile(
                descriptorPath,
                SpaceDescriptorContract.MaximumByteLength);
        SpaceContext first = new(
            SpaceDescriptorCodec.Deserialize(firstBytes),
            root,
            SpaceDescriptorCodec.ComputeRawSha256(firstBytes));
        SpaceCreationIntent.RequireReady(first);
        string journalPath = Path.Combine(
            root.CanonicalPath,
            SpaceCreationIntent.FileName);
        byte[] firstJournal =
            SpaceRegistryFile.ReadFile(journalPath, 4096);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] secondBytes =
            SpaceRegistryFile.ReadFile(
                descriptorPath,
                SpaceDescriptorContract.MaximumByteLength);
        SpaceContext second = new(
            SpaceDescriptorCodec.Deserialize(secondBytes),
            root,
            SpaceDescriptorCodec.ComputeRawSha256(secondBytes));
        SpaceCreationIntent.RequireReady(second);
        byte[] secondJournal =
            SpaceRegistryFile.ReadFile(journalPath, 4096);
        if (!firstBytes.AsSpan().SequenceEqual(secondBytes)
            || !firstJournal.AsSpan().SequenceEqual(
                secondJournal)
            || first.Descriptor != second.Descriptor
            || first.DescriptorSha256
                != second.DescriptorSha256
            || first.SpaceId != owner.SpaceId
            || first.DescriptorSha256
                != owner.DescriptorSha256)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.target_changed");
        }
        return new RenameTargetObservation(
            second,
            root,
            secondBytes,
            secondJournal,
            SpaceDescriptorCodec.ComputeRawSha256(
                secondJournal),
            SpaceCreationIntent.ReadReadyReference(
                root.Identity,
                owner.SpaceId,
                second.DescriptorSha256,
                secondJournal));
    }

    private static void ValidateRenameRequest(
        ManagedSpaceRenameRequest request,
        RenameTargetObservation observation)
    {
        if (request.CurrentSpaceId
                == request.TargetSpaceId
            || request.OperationId == Guid.Empty
            || !StringComparer.OrdinalIgnoreCase.Equals(
                request.ExpectedCanonicalRoot,
                observation.Root.CanonicalPath)
            || request.ExpectedRootIdentity
                != observation.Root.Identity
            || !StringComparer.Ordinal.Equals(
                request.ExpectedOldDescriptorSha256,
                observation.Context.DescriptorSha256)
            || !StringComparer.Ordinal.Equals(
                request.ExpectedOldInitializationJournalSha256,
                observation.JournalSha256)
            || !StringComparer.Ordinal.Equals(
                request.NewDisplayName,
                request.NewDisplayName.Trim()))
        {
            throw new ManagedSpaceRenameException(
                "space.rename.preview_stale");
        }
    }

    private static RenameIntentFileState ObserveIntentState(
        SpaceRegistryFile.Session session,
        SpaceRootRegistration owner,
        RootIdentitySnapshot root,
        ManagedSpaceRenameIntent intent)
    {
        if (owner.SpaceId != intent.TargetSpaceId
            || owner.Identity != intent.RootIdentity
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(
                    owner.CanonicalPath),
                Path.TrimEndingDirectorySeparator(
                    intent.CanonicalRoot))
            || root.Identity != intent.RootIdentity
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(
                    root.CanonicalPath),
                Path.TrimEndingDirectorySeparator(
                    intent.CanonicalRoot)))
        {
            return RenameIntentFileState.Conflict(
                "space.rename.recovery_root_changed");
        }

        RootClaimLeaseReference initializerReference;
        try
        {
            initializerReference =
                SpaceCreationIntent.ReadReadyReference(
                    intent.RootIdentity,
                    intent.TargetSpaceId,
                    intent.OldDescriptorSha256,
                    intent.OldJournalBytes);
        }
        catch (SpaceInitializationException)
        {
            return RenameIntentFileState.Conflict(
                "space.rename.recovery_initializer_mismatch");
        }
        byte[] expectedNewJournal =
            SpaceCreationIntent.CreateReadyBytes(
                initializerReference,
                intent.NewDescriptorSha256);
        if (!expectedNewJournal.AsSpan().SequenceEqual(
                intent.NewJournalBytes))
        {
            return RenameIntentFileState.Conflict(
                "space.rename.recovery_journal_mismatch");
        }

        byte[] descriptor = SpaceRegistryFile.ReadFile(
            Path.Combine(
                root.CanonicalPath,
                SpaceDescriptorContract.RelativeFileName),
            SpaceDescriptorContract.MaximumByteLength);
        byte[] journal = SpaceRegistryFile.ReadFile(
            Path.Combine(
                root.CanonicalPath,
                SpaceCreationIntent.FileName),
            4096);
        RenameStep descriptorStep = Classify(
            descriptor,
            intent.OldDescriptorBytes,
            intent.NewDescriptorBytes);
        RenameStep journalStep = Classify(
            journal,
            intent.OldJournalBytes,
            intent.NewJournalBytes);
        RenameStep registryStep =
            owner.DescriptorSha256
                == intent.OldDescriptorSha256
                ? RenameStep.Old
                : owner.DescriptorSha256
                    == intent.NewDescriptorSha256
                    ? RenameStep.New
                    : RenameStep.Conflict;
        bool allowedProgress =
            descriptorStep is not RenameStep.Conflict
            && journalStep is not RenameStep.Conflict
            && registryStep is not RenameStep.Conflict
            && (descriptorStep, journalStep,
                registryStep) is
                (RenameStep.Old, RenameStep.Old,
                    RenameStep.Old)
                or (RenameStep.New, RenameStep.Old,
                    RenameStep.Old)
                or (RenameStep.New, RenameStep.New,
                    RenameStep.Old)
                or (RenameStep.New, RenameStep.New,
                    RenameStep.New);
        bool allOld =
            descriptorStep == RenameStep.Old
            && journalStep == RenameStep.Old
            && registryStep == RenameStep.Old;
        bool allNew =
            descriptorStep == RenameStep.New
            && journalStep == RenameStep.New
            && registryStep == RenameStep.New;
        bool valid = intent.State switch
        {
            ManagedSpaceRenameIntentState.Prepared =>
                allowedProgress,
            ManagedSpaceRenameIntentState.Completed =>
                allNew,
            _ => false
        };
        string code =
            !valid
                ? intent.State
                    == ManagedSpaceRenameIntentState.Completed
                    ? "space.rename.completed_replay_conflict"
                    : "space.rename.recovery_conflict"
                : intent.State
                    == ManagedSpaceRenameIntentState.Completed
                    ? "space.rename.completed_cleanup_ready"
                    : allOld
                        ? "space.rename.recovery_confirmation_required"
                        : "space.rename.recovery_ready";
        return new RenameIntentFileState(
            descriptorStep,
            journalStep,
            registryStep,
            valid,
            code);
    }

    private ManagedSpaceRenameResult ResumeRenameLocked(
        SpaceRegistryFile.Session session,
        SpaceRootRegistration owner,
        RootIdentitySnapshot root,
        ManagedSpaceRenameIntent intent)
    {
        RenameIntentFileState state =
            ObserveIntentState(
                session,
                owner,
                root,
                intent);
        if (!state.CanRecover)
        {
            return RenameResult(
                completed: false,
                recoveryRequired: true,
                state.Code,
                intent,
                session.Document.Generation);
        }

        string descriptorPath = Path.Combine(
            root.CanonicalPath,
            SpaceDescriptorContract.RelativeFileName);
        string journalPath = Path.Combine(
            root.CanonicalPath,
            SpaceCreationIntent.FileName);
        if (state.Descriptor == RenameStep.Old
            && !PublishStep(
                descriptorPath,
                intent.OldDescriptorBytes,
                intent.NewDescriptorBytes,
                out string? descriptorFailure))
        {
            return RenameResult(
                false,
                true,
                descriptorFailure
                    ?? "space.rename.descriptor_failed",
                intent,
                session.Document.Generation);
        }
        if (state.Journal == RenameStep.Old
            && !PublishStep(
                journalPath,
                intent.OldJournalBytes,
                intent.NewJournalBytes,
                out string? journalFailure))
        {
            return RenameResult(
                false,
                true,
                journalFailure
                    ?? "space.rename.journal_failed",
                intent,
                session.Document.Generation);
        }

        long? registryGeneration =
            session.Document.Generation;
        if (state.Registry == RenameStep.Old)
        {
            var renamed = new SpaceRootRegistration(
                owner.SpaceId,
                owner.CanonicalPath,
                owner.Identity,
                intent.NewDescriptorSha256);
            var next = new SpaceRegistryDocument(
                session.Document.UserScope,
                checked(session.Document.Generation + 1),
                session.Document.CatalogState,
                session.Document.Ownerships.Select(
                    item => item == owner
                        ? renamed
                        : item),
                session.Document.WriterSessions);
            try
            {
                session.CommitRename(next, owner, renamed);
                registryGeneration = checked(
                    registryGeneration.Value + 1);
            }
            catch (SpaceMetadataPublicationException exception)
                when (exception.CurrentState
                    == SpaceMetadataCurrentState.NewCurrent
                    && RegistryHasDigest(
                        session.DirectoryPath,
                        owner.SpaceId,
                        intent.NewDescriptorSha256))
            {
                registryGeneration = checked(
                    registryGeneration.Value + 1);
            }
            catch (Exception exception)
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.registry_recovery_required",
                    exception);
            }
        }

        long finalRegistryGeneration =
            registryGeneration.Value;
        if (!VerifyPublishedRename(
                session.DirectoryPath,
                owner,
                root,
                intent,
                finalRegistryGeneration))
        {
            return RenameResult(
                completed: false,
                recoveryRequired: true,
                "space.rename.final_verification_pending",
                intent,
                finalRegistryGeneration);
        }

        string intentPath =
            ManagedSpaceRenameIntent.PathFor(
                session.DirectoryPath,
                owner.SpaceId);
        try
        {
            if (intent.State
                == ManagedSpaceRenameIntentState.Prepared)
            {
                intent.PublishCompleted(intentPath);
            }
            ManagedSpaceRenameIntent.Delete(
                intentPath);
            return RenameResult(
                completed: true,
                recoveryRequired: false,
                "space.rename.completed",
                intent,
                registryGeneration);
        }
        catch (SpaceMetadataPublicationException exception)
            when (exception.CurrentState
                == SpaceMetadataCurrentState.NewCurrent)
        {
            try
            {
                ManagedSpaceRenameIntent.Delete(
                    intentPath);
                return RenameResult(
                    true,
                    false,
                    "space.rename.completed",
                    intent,
                    registryGeneration);
            }
            catch (Exception deleteException)
            {
                throw new ManagedSpaceRenameException(
                    "space.rename.completed_cleanup_pending",
                    deleteException);
            }
        }
        catch (Exception exception)
        {
            throw new ManagedSpaceRenameException(
                "space.rename.completed_cleanup_pending",
                exception);
        }
    }

    private static bool PublishStep(
        string path,
        byte[] oldBytes,
        byte[] newBytes,
        out string? failureCode)
    {
        try
        {
            SpaceMetadataPublication.Publish(
                path,
                oldBytes,
                newBytes);
            failureCode = null;
            return true;
        }
        catch (SpaceMetadataPublicationException exception)
            when (exception.CurrentState
                == SpaceMetadataCurrentState.NewCurrent)
        {
            failureCode = null;
            return true;
        }
        catch (Exception)
        {
            failureCode =
                "space.rename.metadata_recovery_required";
            return false;
        }
    }

    private static bool RegistryHasDigest(
        string directoryPath,
        SpaceId targetSpaceId,
        string expectedDigest) =>
        TryReadRegistry(
            directoryPath,
            out SpaceRegistryDocument? document)
        && document is not null
        && document.Ownerships.Any(owner =>
            owner.SpaceId == targetSpaceId
            && owner.DescriptorSha256
                == expectedDigest);

    private static bool VerifyPublishedRename(
        string directoryPath,
        SpaceRootRegistration expectedOwner,
        RootIdentitySnapshot root,
        ManagedSpaceRenameIntent intent,
        long expectedGeneration)
    {
        try
        {
            byte[] descriptor = SpaceRegistryFile.ReadFile(
                Path.Combine(
                    root.CanonicalPath,
                    SpaceDescriptorContract.RelativeFileName),
                SpaceDescriptorContract.MaximumByteLength);
            byte[] journal = SpaceRegistryFile.ReadFile(
                Path.Combine(
                    root.CanonicalPath,
                    SpaceCreationIntent.FileName),
                4096);
            if (!descriptor.AsSpan().SequenceEqual(
                    intent.NewDescriptorBytes)
                || !journal.AsSpan().SequenceEqual(
                    intent.NewJournalBytes)
                || !TryReadRegistry(
                    directoryPath,
                    out SpaceRegistryDocument? document)
                || document is null
                || document.Generation
                    != expectedGeneration)
            {
                return false;
            }
            SpaceRootRegistration? owner =
                document.Ownerships.SingleOrDefault(item =>
                    item.SpaceId == expectedOwner.SpaceId);
            return owner is not null
                && owner.CanonicalPath
                    == expectedOwner.CanonicalPath
                && owner.Identity == expectedOwner.Identity
                && owner.DescriptorSha256
                    == intent.NewDescriptorSha256;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadRegistry(
        string directoryPath,
        out SpaceRegistryDocument? document)
    {
        try
        {
            byte[] bytes = SpaceRegistryFile.ReadFile(
                Path.Combine(
                    directoryPath,
                    SpaceRegistryFile.RegistryFileName),
                SpaceRegistryCodec.MaximumByteLength);
            using (System.Text.Json.JsonDocument json =
                System.Text.Json.JsonDocument.Parse(bytes))
            {
                bool version3 =
                    json.RootElement.TryGetProperty(
                        "schemaVersion",
                        out System.Text.Json.JsonElement version)
                    && version.ValueKind
                        == System.Text.Json.JsonValueKind.Number
                    && version.TryGetInt32(out int schema)
                    && schema == 3;
                document = version3
                    ? SpaceRegistryV3Codec.Deserialize(bytes)
                        .Registry
                    : SpaceRegistryCodec.Deserialize(bytes);
            }
            return true;
        }
        catch
        {
            document = null;
            return false;
        }
    }

    private static RenameStep Classify(
        byte[] current,
        byte[] oldBytes,
        byte[] newBytes) =>
        current.AsSpan().SequenceEqual(oldBytes)
            ? RenameStep.Old
            : current.AsSpan().SequenceEqual(newBytes)
                ? RenameStep.New
                : RenameStep.Conflict;

    private static ManagedSpaceRenameResult RenameResult(
        bool completed,
        bool recoveryRequired,
        string code,
        ManagedSpaceRenameIntent intent,
        long? registryGeneration) =>
        new(
            completed,
            recoveryRequired,
            code,
            intent.OperationId,
            intent.TargetSpaceId,
            intent.NewDisplayName,
            intent.OldDescriptorSha256,
            intent.NewDescriptorSha256,
            registryGeneration);

    private static ManagedSpaceRenameException RenameFailure(
        Exception exception,
        string fallback) =>
        exception is ManagedSpaceRenameException rename
            ? rename
            : new ManagedSpaceRenameException(
                exception switch
                {
                    SpaceClaimException claim => claim.Code,
                    ManagedSpaceResolutionException resolution =>
                        resolution.Code,
                    SpaceInitializationException initialization =>
                        initialization.Code,
                    SpaceMetadataPublicationException publication =>
                        publication.CurrentState
                            == SpaceMetadataCurrentState.NewCurrent
                            ? "space.rename.recovery_required"
                            : "space.rename.metadata_unknown",
                    ArgumentException =>
                        "space.rename.name_invalid",
                    _ => fallback
                },
                exception);

    private enum RenameStep
    {
        Old,
        New,
        Conflict
    }

    private sealed record RenameTargetObservation(
        SpaceContext Context,
        RootIdentitySnapshot Root,
        byte[] DescriptorBytes,
        byte[] JournalBytes,
        string JournalSha256,
        RootClaimLeaseReference InitializerReference);

    private sealed record RenameIntentFileState(
        RenameStep Descriptor,
        RenameStep Journal,
        RenameStep Registry,
        bool CanRecover,
        string Code)
    {
        public static RenameIntentFileState Conflict(
            string code) =>
            new(
                RenameStep.Conflict,
                RenameStep.Conflict,
                RenameStep.Conflict,
                false,
                code);
    }
}
