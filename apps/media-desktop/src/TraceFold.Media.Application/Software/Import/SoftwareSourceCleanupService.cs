namespace TraceFold.Media.Application.Software.Import;

public sealed class SoftwareSourceCleanupService(
    ISoftwareSourceCleanupStore store) : ISoftwareSourceCleanupService
{
    private readonly ISoftwareSourceCleanupStore _store = store
        ?? throw new ArgumentNullException(nameof(store));

    public Task<SoftwareSourceCleanupObservation?> ReadAsync(
        Guid importOperationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (importOperationId == Guid.Empty)
            throw Invalid();
        return _store.ReadAsync(importOperationId, cancellationToken);
    }

    public async Task<SoftwareSourceCleanupObservation> KeepAsync(
        SoftwareSourceKeepRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(request);
        SoftwareSourceCleanupObservation observation =
            await _store.KeepAsync(request, cancellationToken)
                .ConfigureAwait(false);
        if (observation is null
            || !MatchesBinding(observation, request)
            || observation.State != SoftwareSourceCleanupState.Declined
            || observation.CommitKnowledge
                != SoftwareImportCommitKnowledge.Confirmed
            || observation.Eligibility
                != SoftwareSourceCleanupEligibility.AlreadyDeclined)
        {
            throw Contract();
        }
        return observation;
    }

    private static void Validate(SoftwareSourceKeepRequest request)
    {
        if (request is null
            || request.ImportOperationId == Guid.Empty
            || request.PackageId == Guid.Empty
            || string.IsNullOrWhiteSpace(
                request.ExpectedIntentFingerprint)
            || request.ExpectedIntentFingerprint.Length != 64
            || !request.ExpectedIntentFingerprint.All(Uri.IsHexDigit)
            || request.ExpectedPublished is null
            || request.ExpectedState is not (
                SoftwareSourceCleanupState.Kept
                or SoftwareSourceCleanupState.Declined))
        {
            throw Invalid();
        }
    }

    private static bool MatchesBinding(
        SoftwareSourceCleanupObservation observation,
        SoftwareSourceKeepRequest request) =>
        observation.ImportOperationId == request.ImportOperationId
        && observation.PackageId == request.PackageId
        && observation.Intent.ImportOperationId
            == request.ImportOperationId
        && observation.Intent.ProposedPackageId
            == request.PackageId
        && string.Equals(
            observation.Intent.Fingerprint,
            request.ExpectedIntentFingerprint,
            StringComparison.Ordinal)
        && observation.Published == request.ExpectedPublished;

    private static SoftwareImportException Invalid() =>
        new(
            SoftwareImportCode.InvalidRequest,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.NotAttempted);

    private static SoftwareImportException Contract() =>
        new(
            SoftwareImportCode.StoreContract,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown);
}
