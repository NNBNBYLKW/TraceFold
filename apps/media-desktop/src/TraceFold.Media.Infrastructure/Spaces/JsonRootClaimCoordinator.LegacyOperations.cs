using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private CreatedWorkRoot CreateLegacyWorkRoot(LegacySession legacy, LegacyWorkRootPurpose requested,
        string? destinationParent, CancellationToken token)
    {
        WriterRootPurpose purpose = requested switch
        {
            LegacyWorkRootPurpose.RestoreStaging => WriterRootPurpose.LegacyRestoreStaging,
            LegacyWorkRootPurpose.TemporaryWork => WriterRootPurpose.LegacyTemporaryWork,
            LegacyWorkRootPurpose.BackupDestination => WriterRootPurpose.LegacyBackupDestination,
            LegacyWorkRootPurpose.LibraryIncoming => WriterRootPurpose.LegacyLibraryIncoming,
            _ => throw new ArgumentException("writer.unknown_legacy_work_purpose")
        };
        RootCreation borrowed = BorrowLegacyOperationOwner(legacy, token);
        try
        {
            var source = new WorkRootSource(borrowed.Root!, null, legacy.StartupPathsOrNull?.DefaultWorkDirectory,
                borrowed.Registration.Roots, requested == LegacyWorkRootPurpose.LibraryIncoming ? legacy.RequireLibraryRole() : null);
            return CreateWorkRoot(borrowed, source, purpose, destinationParent, token);
        }
        catch (ManagedWorkRootCreationException exception)
        {
            throw new LegacyWriterCreationException(exception.Stage, exception.ReservationCommitted,
                exception.PromotionCommitted, exception.KnownOwnedPaths, exception);
        }
        finally
        {
            // This borrowed view never owns/closes the live parent's resources.
            // Both successful and NewCurrent ambiguous publication advance the
            // actual parent's exact revision/union before any caller can reenter.
            if (borrowed.ModelUnion is not null)
                legacy.Update(borrowed.Registration.Revision, borrowed.ModelUnion, []);
        }
    }

    private RootCreation BorrowLegacyOperationOwner(LegacySession legacy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SpaceRegistryFile.Session? locked = null;
        RootCreation? result = null;
        Exception? primary = null;
        try
        {
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration record = RequireLegacyRecord(locked, legacy);
            result = new RootCreation(this, record, locked.NamespaceIdentity, locked.Document.Generation,
                legacy.File, legacy.Guards, new CreationProgress())
            {
                Root = legacy.UsedRootUnion[0].Anchor,
                ModelUnion = legacy.UsedRootUnion.ToArray()
            };
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.legacy_operation_owner_unavailable", SpacesFailurePhase.OperationReservation);
        return result ?? throw new SpaceClaimException("writer.legacy_operation_owner_missing");
    }

    private void ValidateLegacyWorkRoot(WriterRootRegistration reference, WriterRootReservation fresh,
        RootIdentitySnapshot dataRoot, IReadOnlyList<WriterRootRegistration> generalRoots, List<IRootIdentityHandle> guards) =>
        ValidateWorkRoot(reference, fresh, new WorkRootSource(dataRoot, null, null, generalRoots), guards);
}
