namespace TraceFold.Media.Domain.Analysis;

public enum AnalysisJobState
{
    Queued,
    Claimed,
    Running,
    Cancelling,
    Interrupted,
    Cancelled,
    Completed,
    Failed,
    Unknown,
    Stale
}

public enum AnalysisJobTransitionKind
{
    Claim,
    Start,
    CancelQueued,
    CancelInterrupted,
    RequestCancellation,
    ConfirmCancellation,
    Interrupt,
    Resume,
    Complete,
    Fail,
    ReconcileAfterRestart,
    RenewClaim,
    MarkStale
}

public sealed record AnalysisJobClaim
{
    public AnalysisJobClaim(
        Guid ownerId,
        Guid ownershipToken,
        DateTimeOffset claimedAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        if (ownerId == Guid.Empty
            || ownershipToken == Guid.Empty
            || claimedAtUtc == default
            || expiresAtUtc <= claimedAtUtc)
        {
            throw Invalid();
        }
        OwnerId = ownerId;
        OwnershipToken = ownershipToken;
        ClaimedAtUtc = claimedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public Guid OwnerId { get; }

    public Guid OwnershipToken { get; }

    public DateTimeOffset ClaimedAtUtc { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public bool IsOwnedBy(Guid ownerId, Guid ownershipToken) =>
        OwnerId == ownerId && OwnershipToken == ownershipToken;

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidJob);
}

public sealed record AnalysisJob
{
    private AnalysisJob(
        Guid jobId,
        AnalysisIntentIdentity intent,
        AnalysisJobState state,
        long revision,
        int attempt,
        AnalysisJobClaim? claim,
        Guid? artifactId,
        string? reasonCode,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        JobId = jobId;
        Intent = intent;
        State = state;
        Revision = revision;
        Attempt = attempt;
        Claim = claim;
        ArtifactId = artifactId;
        ReasonCode = reasonCode;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid JobId { get; }

    public AnalysisIntentIdentity Intent { get; }

    public AnalysisJobState State { get; }

    public long Revision { get; }

    public int Attempt { get; }

    public AnalysisJobClaim? Claim { get; }

    public Guid? ArtifactId { get; }

    public string? ReasonCode { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset UpdatedAtUtc { get; }

    public bool IsTerminal =>
        State is AnalysisJobState.Cancelled
            or AnalysisJobState.Stale
            or AnalysisJobState.Completed
            or AnalysisJobState.Failed;

    public static AnalysisJob CreateQueued(
        Guid jobId,
        AnalysisIntentIdentity intent,
        DateTimeOffset createdAtUtc)
    {
        if (jobId == Guid.Empty
            || intent is null
            || createdAtUtc == default)
        {
            throw Invalid();
        }
        return new(
            jobId,
            intent,
            AnalysisJobState.Queued,
            revision: 0,
            attempt: 1,
            claim: null,
            artifactId: null,
            reasonCode: null,
            createdAtUtc,
            createdAtUtc);
    }

    public static AnalysisJob Restore(
        Guid jobId,
        AnalysisIntentIdentity intent,
        AnalysisJobState state,
        long revision,
        int attempt,
        AnalysisJobClaim? claim,
        Guid? artifactId,
        string? reasonCode,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        if (jobId == Guid.Empty
            || intent is null
            || !Enum.IsDefined(state)
            || revision < 0
            || attempt <= 0
            || revision < MinimumRevision(state, attempt)
            || artifactId == Guid.Empty
            || createdAtUtc == default
            || updatedAtUtc < createdAtUtc
            || (state != AnalysisJobState.Completed && artifactId is not null)
            || (state == AnalysisJobState.Completed && artifactId is null))
        {
            throw Invalid();
        }
        bool requiresClaim = state is
            AnalysisJobState.Claimed
            or AnalysisJobState.Running
            or AnalysisJobState.Cancelling;
        if ((requiresClaim && claim is null)
            || (!requiresClaim
                && state != AnalysisJobState.Unknown
                && claim is not null)
            || claim is not null
                && (claim.ClaimedAtUtc < createdAtUtc
                    || claim.ClaimedAtUtc > updatedAtUtc))
        {
            throw Invalid();
        }
        if ((state is
                AnalysisJobState.Interrupted
                or AnalysisJobState.Failed
                or AnalysisJobState.Stale)
            && string.IsNullOrWhiteSpace(reasonCode))
        {
            throw Invalid();
        }
        return new(
            jobId,
            intent,
            state,
            revision,
            attempt,
            claim,
            artifactId,
            reasonCode,
            createdAtUtc,
            updatedAtUtc);
    }

    internal AnalysisJob Advance(
        AnalysisJobState state,
        int attempt,
        AnalysisJobClaim? claim,
        Guid? artifactId,
        string? reasonCode,
        DateTimeOffset updatedAtUtc) =>
        new(
            JobId,
            Intent,
            state,
            checked(Revision + 1),
            attempt,
            claim,
            artifactId,
            reasonCode,
            CreatedAtUtc,
            updatedAtUtc);

    private static long MinimumRevision(
        AnalysisJobState state,
        int attempt)
    {
        long offset = state switch
        {
            AnalysisJobState.Queued => 0,
            AnalysisJobState.Claimed => 1,
            AnalysisJobState.Running => 2,
            AnalysisJobState.Cancelling => 3,
            AnalysisJobState.Interrupted => 2,
            AnalysisJobState.Cancelled => 1,
            AnalysisJobState.Completed => 3,
            AnalysisJobState.Failed => 2,
            AnalysisJobState.Unknown => 1,
            AnalysisJobState.Stale => 1,
            _ => throw Invalid()
        };
        return checked(offset + 3L * (attempt - 1));
    }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidJob);
}

public sealed record AnalysisJobTransition(
    Guid TransitionId,
    Guid JobId,
    long ExpectedRevision,
    AnalysisJobTransitionKind Kind,
    DateTimeOffset RecordedAtUtc,
    AnalysisJobClaim? NewClaim = null,
    Guid? ClaimOwnerId = null,
    Guid? OwnershipToken = null,
    Guid? ArtifactId = null,
    string? ReasonCode = null);

public static class AnalysisJobStateMachine
{
    public static AnalysisJob Apply(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(transition);
        if (current.IsTerminal
            || transition.TransitionId == Guid.Empty
            || transition.JobId != current.JobId
            || transition.ExpectedRevision != current.Revision
            || !Enum.IsDefined(transition.Kind)
            || transition.RecordedAtUtc < current.UpdatedAtUtc)
        {
            throw Invalid();
        }

        return transition.Kind switch
        {
            AnalysisJobTransitionKind.Claim =>
                Claim(current, transition),
            AnalysisJobTransitionKind.Start =>
                Start(current, transition),
            AnalysisJobTransitionKind.CancelQueued =>
                CancelQueued(current, transition),
            AnalysisJobTransitionKind.CancelInterrupted =>
                CancelInterrupted(current, transition),
            AnalysisJobTransitionKind.RequestCancellation =>
                RequestCancellation(current, transition),
            AnalysisJobTransitionKind.ConfirmCancellation =>
                ConfirmCancellation(current, transition),
            AnalysisJobTransitionKind.Interrupt =>
                Interrupt(current, transition),
            AnalysisJobTransitionKind.Resume =>
                Resume(current, transition),
            AnalysisJobTransitionKind.Complete =>
                Complete(current, transition),
            AnalysisJobTransitionKind.Fail =>
                Fail(current, transition),
            AnalysisJobTransitionKind.ReconcileAfterRestart =>
                ReconcileAfterRestart(current, transition),
            AnalysisJobTransitionKind.RenewClaim =>
                RenewClaim(current, transition),
            AnalysisJobTransitionKind.MarkStale =>
                MarkStale(current, transition),
            _ => throw Invalid()
        };
    }

    private static AnalysisJob Claim(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        AnalysisJobClaim claim = transition.NewClaim
            ?? throw Invalid();
        if (current.State != AnalysisJobState.Queued
            || claim.ClaimedAtUtc < current.UpdatedAtUtc
            || claim.ClaimedAtUtc > transition.RecordedAtUtc
            || claim.ExpiresAtUtc <= transition.RecordedAtUtc)
        {
            throw Invalid();
        }
        return current.Advance(
            AnalysisJobState.Claimed,
            current.Attempt,
            claim,
            artifactId: null,
            reasonCode: null,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob Start(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        RequireClaim(current, transition);
        if (current.State != AnalysisJobState.Claimed)
            throw Invalid();
        return current.Advance(
            AnalysisJobState.Running,
            current.Attempt,
            current.Claim,
            artifactId: null,
            reasonCode: null,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob CancelQueued(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        if (current.State == AnalysisJobState.Queued)
        {
            return current.Advance(
                AnalysisJobState.Cancelled,
                current.Attempt,
                claim: null,
                artifactId: null,
                reasonCode: NullIfEmpty(transition.ReasonCode),
                transition.RecordedAtUtc);
        }
        if (current.State == AnalysisJobState.Claimed)
        {
            RequireClaim(current, transition);
            return current.Advance(
                AnalysisJobState.Cancelled,
                current.Attempt,
                claim: null,
                artifactId: null,
                reasonCode: NullIfEmpty(transition.ReasonCode),
                transition.RecordedAtUtc);
        }
        throw Invalid();
    }

    private static AnalysisJob RequestCancellation(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        RequireClaim(current, transition);
        if (current.State != AnalysisJobState.Running)
            throw Invalid();
        return current.Advance(
            AnalysisJobState.Cancelling,
            current.Attempt,
            current.Claim,
            artifactId: null,
            reasonCode: NullIfEmpty(transition.ReasonCode),
            transition.RecordedAtUtc);
    }

    private static AnalysisJob CancelInterrupted(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        if (current.State != AnalysisJobState.Interrupted)
            throw Invalid();
        return current.Advance(
            AnalysisJobState.Cancelled,
            current.Attempt,
            claim: null,
            artifactId: null,
            reasonCode: NullIfEmpty(transition.ReasonCode),
            transition.RecordedAtUtc);
    }

    private static AnalysisJob ConfirmCancellation(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        RequireClaim(current, transition);
        if (current.State != AnalysisJobState.Cancelling)
            throw Invalid();
        return current.Advance(
            AnalysisJobState.Cancelled,
            current.Attempt,
            claim: null,
            artifactId: null,
            reasonCode: NullIfEmpty(transition.ReasonCode)
                ?? current.ReasonCode,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob Interrupt(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        RequireClaim(current, transition);
        if (current.State is not (
                AnalysisJobState.Claimed
                or AnalysisJobState.Running
                or AnalysisJobState.Cancelling)
            || string.IsNullOrWhiteSpace(transition.ReasonCode))
        {
            throw Invalid();
        }
        return current.Advance(
            AnalysisJobState.Interrupted,
            current.Attempt,
            claim: null,
            artifactId: null,
            reasonCode: transition.ReasonCode,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob Resume(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        if (current.State != AnalysisJobState.Interrupted
            || current.Attempt == int.MaxValue)
        {
            throw Invalid();
        }
        return current.Advance(
            AnalysisJobState.Queued,
            checked(current.Attempt + 1),
            claim: null,
            artifactId: null,
            reasonCode: null,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob Complete(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        RequireClaim(current, transition);
        if (current.State != AnalysisJobState.Running
            || transition.ArtifactId is null
            || transition.ArtifactId == Guid.Empty)
        {
            throw Invalid();
        }
        return current.Advance(
            AnalysisJobState.Completed,
            current.Attempt,
            claim: null,
            transition.ArtifactId,
            reasonCode: null,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob Fail(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        RequireClaim(current, transition);
        if (current.State is not (
                AnalysisJobState.Claimed
                or AnalysisJobState.Running
                or AnalysisJobState.Cancelling)
            || string.IsNullOrWhiteSpace(transition.ReasonCode))
        {
            throw Invalid();
        }
        return current.Advance(
            AnalysisJobState.Failed,
            current.Attempt,
            claim: null,
            artifactId: null,
            reasonCode: transition.ReasonCode,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob ReconcileAfterRestart(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        if (current.State is not (
                AnalysisJobState.Claimed
                or AnalysisJobState.Running
                or AnalysisJobState.Cancelling))
        {
            throw Invalid();
        }
        return current.Advance(
            AnalysisJobState.Interrupted,
            current.Attempt,
            claim: null,
            artifactId: null,
            reasonCode: NullIfEmpty(transition.ReasonCode)
                ?? "analysis.job.recovered_after_restart",
            transition.RecordedAtUtc);
    }

    private static AnalysisJob RenewClaim(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        RequireClaim(current, transition);
        AnalysisJobClaim currentClaim = current.Claim
            ?? throw Invalid();
        AnalysisJobClaim claim = transition.NewClaim
            ?? throw Invalid();
        if (current.State is not (
                AnalysisJobState.Claimed
                or AnalysisJobState.Running
                or AnalysisJobState.Cancelling)
            || claim.OwnerId != currentClaim.OwnerId
            || claim.OwnershipToken != currentClaim.OwnershipToken
            || claim.ClaimedAtUtc != currentClaim.ClaimedAtUtc
            || claim.ExpiresAtUtc <= transition.RecordedAtUtc
            || claim.ExpiresAtUtc <= currentClaim.ExpiresAtUtc)
        {
            throw Invalid();
        }
        return current.Advance(
            current.State,
            current.Attempt,
            claim,
            artifactId: null,
            reasonCode: current.ReasonCode,
            transition.RecordedAtUtc);
    }

    private static AnalysisJob MarkStale(
        AnalysisJob current,
        AnalysisJobTransition transition)
    {
        if (current.State is AnalysisJobState.Unknown
            || string.IsNullOrWhiteSpace(transition.ReasonCode))
        {
            throw Invalid();
        }
        if (current.State is
            AnalysisJobState.Claimed
            or AnalysisJobState.Running
            or AnalysisJobState.Cancelling)
        {
            RequireClaim(current, transition);
        }
        else if (current.State is not (
                     AnalysisJobState.Queued
                     or AnalysisJobState.Interrupted))
        {
            throw Invalid();
        }
        return current.Advance(
            AnalysisJobState.Stale,
            current.Attempt,
            claim: null,
            artifactId: null,
            reasonCode: transition.ReasonCode,
            transition.RecordedAtUtc);
    }

    private static void RequireClaim(
        AnalysisJob job,
        AnalysisJobTransition transition)
    {
        AnalysisJobClaim? claim = job.Claim;
        if (claim is null
            || transition.ClaimOwnerId != claim.OwnerId
            || transition.OwnershipToken != claim.OwnershipToken
            || transition.RecordedAtUtc >= claim.ExpiresAtUtc)
        {
            throw Invalid();
        }
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidTransition);
}
