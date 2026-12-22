using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Source-only trusted Initialize verifier for the currently retained managed
/// space. It consumes immutable first-activation evidence and never creates or
/// appends activation records. Constructing this object grants no authority.
/// </summary>
internal sealed class CurrentSpaceAnalysisGenerationBoundaryVerifier
{
    private readonly JsonRootClaimCoordinator _coordinator;
    private readonly TimeProvider _timeProvider;

    internal CurrentSpaceAnalysisGenerationBoundaryVerifier(
        JsonRootClaimCoordinator coordinator,
        TimeProvider? timeProvider = null)
    {
        _coordinator = coordinator
            ?? throw new ArgumentNullException(nameof(coordinator));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal AnalysisGenerationBoundaryVerificationResult VerifyInitialize(
        AnalysisGenerationInitializeRequest request,
        IAnalysisGrantPersistenceSpaceUse spaceUse)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(spaceUse);
        try
        {
            if (!MatchesRetainedSpace(request, spaceUse)
                || !IsInitialProducerPolicy(
                    request.SpaceId,
                    request.InitialGeneration))
            {
                return Unknown();
            }

            AnalysisSpaceActivationReadResult evidence =
                _coordinator.ReadExistingAnalysisSpaceActivation(
                    spaceUse.ManagedLease);
            if (evidence.Status
                    != AnalysisSpaceActivationReadStatus.Found
                || evidence.Event is not AnalysisSpaceActivationReadEvent
                    activation)
            {
                return Unknown();
            }

            AnalysisGenerationEventBinding binding = request.EventBinding;
            if (activation.EventId != request.OperationId
                || binding.EventId != activation.EventId
                || binding.Kind
                    != AnalysisGenerationEventKind.SpaceActivated
                || activation.LeaseReference.SpaceId != activation.SpaceId
                || !string.Equals(
                    activation.DescriptorSha256,
                    spaceUse.Context.DescriptorSha256,
                    StringComparison.Ordinal)
                || activation.SpaceId.Value != request.SpaceId
                || binding.SpaceId != request.SpaceId
                || spaceUse.ManagedLease.Context.SpaceId.Value
                    != request.SpaceId
                || spaceUse.ManagedLease.Reference.SpaceId.Value
                    != request.SpaceId
                || activation.Sequence != binding.EventSequence
                || !SameInstant(
                    activation.ActivatedAtUtc,
                    binding.RecordedAtUtc)
                || _timeProvider.GetUtcNow() < binding.RecordedAtUtc)
            {
                return Unknown();
            }

            return AnalysisGenerationBoundaryVerificationResult.Verified(
                activation.EventId,
                request.EffectFingerprint);
        }
        catch (Exception exception)
            when (exception is not OutOfMemoryException
                and not StackOverflowException)
        {
            return Unknown();
        }
    }

    internal AnalysisGenerationBoundaryVerificationResult VerifyAdvance(
        AnalysisGenerationAdvanceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Unknown();
    }

    private static bool MatchesRetainedSpace(
        AnalysisGenerationInitializeRequest request,
        IAnalysisGrantPersistenceSpaceUse spaceUse)
    {
        return spaceUse.Context is not null
            && spaceUse.DatabaseIdentity is not null
            && spaceUse.ManagedLease is not null
            && spaceUse.Context.SpaceId.Value == request.SpaceId
            && spaceUse.ManagedLease.Context.SpaceId
                == spaceUse.Context.SpaceId
            && spaceUse.ManagedLease.Reference.SpaceId
                == spaceUse.Context.SpaceId
            && spaceUse.ManagedLease.Reference.RootIdentity
                == spaceUse.Context.DataRoot.Identity
            && request.EventBinding.Kind
                == AnalysisGenerationEventKind.SpaceActivated
            && request.EventBinding.SpaceId == request.SpaceId;
    }

    private static bool IsInitialProducerPolicy(
        Guid spaceId,
        AnalysisGrantSourceGeneration generation)
    {
        return generation.SpaceId == spaceId
            && generation.SourceRevision == 0
            && generation.RestoreGeneration == 1
            && generation.RevocationGeneration == 0;
    }

    private static bool SameInstant(
        DateTimeOffset first,
        DateTimeOffset second) =>
        first.UtcDateTime.Ticks == second.UtcDateTime.Ticks;

    private static AnalysisGenerationBoundaryVerificationResult Unknown() =>
        AnalysisGenerationBoundaryVerificationResult.Unknown(
            AnalysisGenerationControlCode.Unknown);
}
