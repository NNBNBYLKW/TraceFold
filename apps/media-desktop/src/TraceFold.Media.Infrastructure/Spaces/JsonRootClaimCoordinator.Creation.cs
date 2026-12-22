using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    /// <summary>
    /// The trusted initializer explicitly attests that its outside-lock DB/copy
    /// work is complete. This layer verifies the exact live owned initializer,
    /// physical root, descriptor and journal; it does NOT validate SQLite/content.
    /// No arbitrary IRootClaimLease implementation or disposed lease is accepted.
    /// </summary>
    public ValueTask CompleteInitializationAsync(IRootClaimLease lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        cancellationToken.ThrowIfCancellationRequested();
        if (lease is CreatedManagedLease created && created.BelongsTo(this))
        {
            created.CompleteInitialization(cancellationToken);
            return ValueTask.CompletedTask;
        }
        throw new SpaceInitializationException("space.live_initializer_lease_required");
    }


    /// <summary>
    /// Append a newly owned managed space to an EXISTING healthy namespace.
    /// Missing registry/namespace never triggers bootstrap or recovery. Returns
    /// the active INITIALIZER writer lease for subsequent initialization/copy/SQLite work
    /// OUTSIDE the short registry lock; no database/schema is created here.
    /// Registration is NOT readiness: CompleteInitializationAsync is required.
    /// </summary>
    public ValueTask<IRootClaimLease> CreateManagedAsync(SpaceDescriptor descriptor,
        string parentDirectory, string directoryName, RootWriterBoundary writerBoundary,
        CancellationToken cancellationToken) =>
        CreateManaged(descriptor, parentDirectory, directoryName, writerBoundary,
            bootstrapNewNamespace: false, cancellationToken);

    /// <summary>
    /// Explicit first-use bootstrap AND first space creation. Caller must have
    /// independently chosen the stable current-user namespace as fresh; absence
    /// alone cannot prove no namespace ever existed. An existing healthy control
    /// plane with an explicit NotInitialized catalog is eligible; initialized,
    /// unknown or old-schema namespaces are rejected. This is not recovery.
    /// </summary>
    public ValueTask<IRootClaimLease> BootstrapAndCreateManagedAsync(SpaceDescriptor descriptor,
        string parentDirectory, string directoryName, RootWriterBoundary writerBoundary,
        CancellationToken cancellationToken) =>
        CreateManaged(descriptor, parentDirectory, directoryName, writerBoundary,
            bootstrapNewNamespace: true, cancellationToken);

    private ValueTask<IRootClaimLease> CreateManaged(SpaceDescriptor descriptor,
        string parentDirectory, string directoryName, RootWriterBoundary writerBoundary,
        bool bootstrapNewNamespace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDirectory);
        OwnedSpaceDirectory.RequireLeaf(directoryName);
        if (!Path.IsPathFullyQualified(parentDirectory) || parentDirectory.Contains('\0'))
        {
            throw new ArgumentException("space.creation_parent_absolute", nameof(parentDirectory));
        }

        if (writerBoundary != RootWriterBoundary.CooperatingManagedWritersOnly)
        {
            throw new SpaceClaimException("space.uncontrolled_writer_boundary");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var progress = new CreationProgress();
        try
        {
            return CreateManagedCore(descriptor, parentDirectory, directoryName,
                bootstrapNewNamespace, cancellationToken, progress);
        }
        catch (Exception exception)
        {
            // No deletion/recursive rollback. Surface the original failure and
            // exact confirmed creations, including already-renamed pending paths.
            throw new ManagedSpaceCreationException(progress.Stage, progress.RegistrationCommitted,
                progress.KnownOwnedPaths, exception, progress.CreatingReservationCommitted);
        }
    }

    private ValueTask<IRootClaimLease> CreateManagedCore(SpaceDescriptor descriptorTemplate,
        string parentDirectory, string directoryName, bool bootstrapNewNamespace,
        CancellationToken cancellationToken, CreationProgress progress)
    {
        var descriptor = new SpaceDescriptor(new SpaceId(Guid.NewGuid()), descriptorTemplate.DisplayName);
        if (descriptor.SpaceId == descriptorTemplate.SpaceId)
            throw new SpaceClaimException("space.creation_id_collision");
        RootCreation? own = null;
        Exception? primary = null;
        IRootClaimLease? result = null;
        try
        {
            own = StartRootCreation(descriptor, parentDirectory, directoryName, bootstrapNewNamespace, progress, cancellationToken);
            PromoteCreatedRoot(own, descriptor, cancellationToken);
            SpaceContext context = own.Context ?? throw new SpaceClaimException("space.created_context_missing");
            result = new CreatedManagedLease(this, own, context);
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        if (primary is not null && own is not null)
        {
            try { own.End(drained: false); }
            catch (Exception exception) { cleanup.Add(exception); }
        }
        ThrowOwnedOperationFailures(primary, cleanup, "space.creation_owned_cleanup_failed");
        return new ValueTask<IRootClaimLease>(result ?? throw new SpaceClaimException("space.creation_result_missing"));
    }
    private static void DisposeCreationResource(IDisposable resource, ICollection<Exception> failures)
    {
        try { resource.Dispose(); }
        catch (Exception exception) { failures.Add(exception); }
    }

    private static void ThrowOwnedOperationFailures(Exception? primary, List<Exception> cleanup, string code,
        SpacesFailurePhase phase = SpacesFailurePhase.Unknown)
    {
        if (cleanup.Count != 0)
        {
            throw new SpacesFailureAggregateException(CaptureSpacesFailure(primary, cleanup, phase, code));
        }
        if (primary is not null)
        {
            if (phase != SpacesFailurePhase.Unknown)
                SpacesFailureFacts.AttachToOwnedException(primary, CaptureSpacesFailure(primary, [], phase, code));
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        }
    }

    private static SpacesFailureFacts CaptureSpacesFailure(Exception? primary, IEnumerable<Exception> cleanup,
        SpacesFailurePhase phase, string code) => new(primary, cleanup, phase, code, KnownSpacesCode(primary));

    private static string? KnownSpacesCode(Exception? failure) => failure switch
    {
        ISpacesFailureFacts known => known.FailureFacts.PrimaryStableCode,
        SpaceClaimException claim => claim.Code,
        SpaceInitializationException initialization => initialization.Code,
        SpaceMetadataPublicationException => "space.metadata_publication_failed",
        _ => null
    };

    private sealed class CreationProgress
    {
        public string Stage { get; set; } = "validated";
        public bool? RegistrationCommitted { get; set; } = false;
        public bool? CreatingReservationCommitted { get; set; } = false;
        public bool? PromotionCommitted { get; set; } = false;
        public List<string> KnownOwnedPaths { get; } = [];
    }
}
