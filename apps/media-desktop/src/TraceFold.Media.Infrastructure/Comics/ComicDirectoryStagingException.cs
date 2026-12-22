using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;

namespace TraceFold.Media.Infrastructure.Comics;

public enum ComicDirectoryStagePhase { AcquireOperation, VerifyRoots, VerifySource, CreatePayload, CopyFiles,
    VerifyTarget, Ready, CleanupChildren, ReleaseOperation, RegisterBeforeCopy }

/// <summary>Confirmed creations only. Paths are diagnostics, never standalone cleanup authority.</summary>
public sealed class ComicDirectoryStagingException : IOException
{
    internal ComicDirectoryStagingException(ComicDirectoryStagePhase phase, Guid? operationId,
        string? outerRoot, string? payloadRoot, IEnumerable<string> knownOwnedChildren, Exception primary,
        IEnumerable<Exception> cleanup, bool? childrenCleaned, bool? operationReleased,
        ComicDirectoryStagingLease? retainedLease = null, IAsyncDisposable? retainedOperationUse = null,
        ComicSourcePreCopyRegistration? preCopyRegistration = null, bool? registrationCallbackCompleted = false)
        : base("comics.directory_stage_failed", primary)
    {
        Phase = phase; OperationId = operationId; OuterRoot = outerRoot; PayloadRoot = payloadRoot;
        KnownOwnedChildren = Array.AsReadOnly(knownOwnedChildren.ToArray());
        CleanupFailures = Array.AsReadOnly(cleanup.ToArray()); ChildrenCleaned = childrenCleaned;
        OperationReleased = operationReleased; RetainedLease = retainedLease;
        RetainedOperationUse = retainedOperationUse;
        PreCopyRegistration = preCopyRegistration; RegistrationCallbackCompleted = registrationCallbackCompleted;
        SpacesFacts = SpacesFailureFacts.TryRead(primary, out SpacesFailureFacts? facts) ? facts : null;
    }
    public ComicDirectoryStagePhase Phase { get; }
    public Guid? OperationId { get; }
    public string? OuterRoot { get; }
    public string? PayloadRoot { get; }
    public IReadOnlyList<string> KnownOwnedChildren { get; }
    public Exception PrimaryFailure => InnerException!;
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public SpacesFailureFacts? SpacesFacts { get; }
    public bool? ChildrenCleaned { get; }
    public bool? OperationReleased { get; }
    /// <summary>Only returned if a writer's closure is unconfirmed; the operation use was deliberately retained.</summary>
    public ComicDirectoryStagingLease? RetainedLease { get; }
    /// <summary>The exact acquired capability when release is unconfirmed; no path/context authorization is fabricated.</summary>
    public IAsyncDisposable? RetainedOperationUse { get; }
    public ComicSourcePreCopyRegistration? PreCopyRegistration { get; }
    /// <summary>Callback acknowledgement only, never a claim that a failed callback's DB commit did not occur.</summary>
    public bool? RegistrationCallbackCompleted { get; }
}
