using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal enum AnalysisConsentPreviewReadStatus
{
    Unknown,
    Rejected,
    Ready
}

internal sealed record AnalysisConsentCurrentReviewRead(
    AnalysisConsentPreviewReadStatus Status,
    AnalysisGenerationCurrentReadResult GenerationRead,
    AnalysisConsentSourceHeadReadResult HeadRead,
    AnalysisConsentSourceHeadPersistenceRow? HeadRow,
    IReadOnlyList<AnalysisTargetIdentity> Targets,
    IReadOnlyList<AnalysisConsentReviewTarget> ReviewTargets,
    string? ReasonCode,
    Exception? PrimaryCause);

internal sealed record AnalysisConsentGenerationPreviewRead(
    AnalysisGenerationCurrentReadResult Result,
    Exception? Cause);

internal sealed record AnalysisConsentSourceHeadPreviewRead(
    AnalysisConsentSourceHeadReadResult Result,
    AnalysisConsentSourceHeadPersistenceRow? Row,
    Exception? Cause);

internal static class AnalysisConsentCommandPreviewReader
{
    private const string GenerationUnknown =
        "analysis.consent.persistence.generation_unknown";
    private const string HeadUnknown =
        "analysis.consent.persistence.head_unknown";
    private const string TargetUnknown =
        "analysis.consent.persistence.target_unknown";

    internal static async ValueTask<AnalysisConsentCurrentReviewRead>
        ReadAsync(
            MediaDesktopDbContext context,
            AnalysisConsentSourceKey source,
            IReadOnlyList<LibrarySelectionEntry> selections,
            CancellationToken cancellationToken)
    {
        AnalysisConsentGenerationPreviewRead generationPreview =
            await ReadGenerationAsync(
                context,
                source.SpaceId,
                cancellationToken);
        AnalysisGenerationCurrentReadResult generationRead =
            generationPreview.Result;
        if (generationRead.Status
            == AnalysisGenerationControlReadStatus.Unknown)
        {
            return Failure(
                AnalysisConsentPreviewReadStatus.Unknown,
                generationRead,
                AnalysisConsentSourceHeadReadResult.Unknown(HeadUnknown),
                null,
                generationRead.ReasonCode ?? GenerationUnknown,
                generationPreview.Cause);
        }
        if (generationRead.Status
            == AnalysisGenerationControlReadStatus.KnownAbsent)
        {
            return Failure(
                AnalysisConsentPreviewReadStatus.Rejected,
                generationRead,
                AnalysisConsentSourceHeadReadResult.Unknown(HeadUnknown),
                null,
                AnalysisConsentSourceCode
                    .CurrentGenerationNotInitialized,
                cause: null);
        }

        AnalysisConsentSourceHeadPreviewRead headPreview =
            await ReadHeadAsync(context, source, cancellationToken);
        AnalysisConsentSourceHeadReadResult headRead =
            headPreview.Result;
        if (headRead.Status == AnalysisConsentReadStatus.Unknown)
        {
            return Failure(
                AnalysisConsentPreviewReadStatus.Unknown,
                generationRead,
                headRead,
                headPreview.Row,
                headRead.ReasonCode ?? HeadUnknown,
                headPreview.Cause);
        }

        AnalysisCurrentTargetsReadResult targetsRead =
            await AnalysisGrantCurrentTargetReader.ReadAsync(
                context,
                source.SpaceId,
                selections.Select(selection => selection.AssetId),
                cancellationToken);
        if (!targetsRead.IsReliable)
        {
            return Failure(
                AnalysisConsentPreviewReadStatus.Unknown,
                generationRead,
                headRead,
                headPreview.Row,
                TargetUnknown,
                cause: null);
        }
        if (targetsRead.Targets.Count != selections.Count)
        {
            return Failure(
                AnalysisConsentPreviewReadStatus.Rejected,
                generationRead,
                headRead,
                headPreview.Row,
                AnalysisConsentSourceCode.StaleSelection,
                cause: null);
        }
        if (targetsRead.Targets.Any(target =>
                target.PageOrderVersion is not null))
        {
            return Failure(
                AnalysisConsentPreviewReadStatus.Rejected,
                generationRead,
                headRead,
                headPreview.Row,
                AnalysisConsentSourceCode.ConsumerUnsupported,
                cause: null);
        }

        Guid[] assetIds = selections
            .Select(selection => selection.AssetId)
            .ToArray();
        var displayRows = await context.MediaAssets
            .AsNoTracking()
            .Where(row =>
                row.LifecycleState == LibraryLifecycleState.Active
                && assetIds.Contains(row.Id))
            .Select(row => new
            {
                row.Id,
                row.DisplayName,
                row.ActualFilename
            })
            .ToListAsync(cancellationToken);
        if (displayRows.Count != selections.Count)
        {
            return Failure(
                AnalysisConsentPreviewReadStatus.Rejected,
                generationRead,
                headRead,
                headPreview.Row,
                AnalysisConsentSourceCode.StaleSelection,
                cause: null);
        }

        Dictionary<Guid, AnalysisTargetIdentity> targets =
            targetsRead.Targets.ToDictionary(target => target.AssetId);
        Dictionary<Guid, (string? DisplayName, string ActualFilename)>
            displays = displayRows.ToDictionary(
                row => row.Id,
                row => (row.DisplayName, row.ActualFilename));
        var reviewTargets =
            new List<AnalysisConsentReviewTarget>(selections.Count);
        foreach (LibrarySelectionEntry selection in selections
                     .OrderBy(selection => selection.Ordinal))
        {
            if (!targets.TryGetValue(
                    selection.AssetId,
                    out AnalysisTargetIdentity? target)
                || target.MetadataVersion
                    != selection.ExpectedMetadataVersion
                || !displays.TryGetValue(
                    selection.AssetId,
                    out var display))
            {
                return Failure(
                    AnalysisConsentPreviewReadStatus.Rejected,
                    generationRead,
                    headRead,
                    headPreview.Row,
                    AnalysisConsentSourceCode.StaleSelection,
                    cause: null);
            }
            reviewTargets.Add(
                new AnalysisConsentReviewTarget(
                    selection.Ordinal,
                    target.AssetId,
                    string.IsNullOrWhiteSpace(display.DisplayName)
                        ? display.ActualFilename
                        : display.DisplayName,
                    display.ActualFilename,
                    target.SourceSha256,
                    target.MetadataVersion,
                    target.PageOrderVersion,
                    target.LifecycleVersion,
                    AnalysisWholeAssetLocator.Instance));
        }

        return new(
            AnalysisConsentPreviewReadStatus.Ready,
            generationRead,
            headRead,
            headPreview.Row,
            Array.AsReadOnly(targetsRead.Targets.ToArray()),
            Array.AsReadOnly(reviewTargets.ToArray()),
            ReasonCode: null,
            PrimaryCause: null);
    }

    private static async ValueTask<AnalysisConsentGenerationPreviewRead>
        ReadGenerationAsync(
            MediaDesktopDbContext context,
            Guid spaceId,
            CancellationToken cancellationToken)
    {
        AnalysisSourceGenerationPersistenceRow? row =
            await context
                .Set<AnalysisSourceGenerationPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == spaceId,
                    cancellationToken);
        if (row is null)
        {
            return new(
                AnalysisGenerationCurrentReadResult.KnownAbsent(),
                Cause: null);
        }
        try
        {
            return new(
                AnalysisGenerationCurrentReadResult.Found(
                    AnalysisGrantPersistenceRowCodec.DecodeGeneration(row)
                        .Generation),
                Cause: null);
        }
        catch (AnalysisPersistenceRowException exception)
        {
            return new(
                AnalysisGenerationCurrentReadResult.Unknown(
                    GenerationUnknown),
                exception);
        }
    }

    private static async ValueTask<AnalysisConsentSourceHeadPreviewRead>
        ReadHeadAsync(
            MediaDesktopDbContext context,
            AnalysisConsentSourceKey source,
            CancellationToken cancellationToken)
    {
        AnalysisConsentSourceHeadPersistenceRow? row =
            await context
                .Set<AnalysisConsentSourceHeadPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == source.SpaceId
                        && value.SourceKind == StorageSourceKind(
                            source.Kind)
                        && value.SourceId == source.SourceId,
                    cancellationToken);
        if (row is null)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.KnownAbsent(),
                Row: null,
                Cause: null);
        }
        try
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(
                    AnalysisConsentSourcePersistenceRowCodec
                        .DecodeHead(row)),
                row,
                Cause: null);
        }
        catch (AnalysisPersistenceRowException exception)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Unknown(
                    HeadUnknown),
                Row: null,
                Cause: exception);
        }
    }

    private static AnalysisConsentCurrentReviewRead Failure(
        AnalysisConsentPreviewReadStatus status,
        AnalysisGenerationCurrentReadResult generationRead,
        AnalysisConsentSourceHeadReadResult headRead,
        AnalysisConsentSourceHeadPersistenceRow? headRow,
        string reasonCode,
        Exception? cause) =>
        new(
            status,
            generationRead,
            headRead,
            headRow,
            [],
            [],
            reasonCode,
            cause);

    private static string StorageSourceKind(
        AnalysisGrantSourceKind kind) =>
        kind.ToString().ToLowerInvariant();
}

internal sealed record AnalysisConsentExpectedSpaceBinding(
    Guid SpaceId,
    RootIdentity DataRootIdentity,
    string DescriptorSha256,
    RootIdentity DatabaseIdentity);

internal sealed class AnalysisConsentReviewedSubmission
{
    private int _consumed;

    internal AnalysisConsentReviewedSubmission(
        AnalysisConsentReview review,
        AnalysisConsentConfirmationRequest request,
        IReadOnlyList<LibrarySelectionEntry> selections,
        IReadOnlyList<AnalysisTargetIdentity> targets,
        AnalysisConsentExpectedSpaceBinding expectedBinding)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(selections);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(expectedBinding);
        LibrarySelectionEntry[] copiedSelections =
            selections.ToArray();
        AnalysisTargetIdentity[] copiedTargets = targets.ToArray();
        if (request.OperationId != review.OperationId
            || request.Source != review.Source
            || request.ExpectedAuthorizationRevision
                != review.ExpectedAuthorizationRevision
            || request.ExpectedGeneration != review.ExpectedGeneration
            || request.TimePolicy != review.TimePolicy
            || request.Capabilities.Count != 1
            || request.Capabilities[0]
                != AnalysisCapability.MetadataRuleCandidates
            || copiedSelections.Length == 0
            || copiedSelections.Any(selection => selection is null)
            || copiedSelections.Any(selection =>
                selection.AssetId == Guid.Empty
                || selection.ExpectedMetadataVersion < 0
                || selection.Ordinal < 0)
            || copiedSelections.Select(selection => selection.AssetId)
                .Distinct().Count() != copiedSelections.Length
            || copiedSelections.Select(selection => selection.Ordinal)
                .Distinct().Count() != copiedSelections.Length
            || review.Targets.Count != copiedSelections.Length
            || request.Selections.Count != copiedSelections.Length
            || copiedTargets.Length != copiedSelections.Length
            || copiedTargets.Select(target => target.AssetId)
                .Distinct().Count() != copiedTargets.Length
            || expectedBinding.SpaceId != request.Source.SpaceId
            || !review.Targets
                .Select(target => target.AssetId)
                .ToHashSet()
                .SetEquals(copiedSelections.Select(
                    selection => selection.AssetId))
            || !review.Targets
                .Select(target => target.Ordinal)
                .ToHashSet()
                .SetEquals(copiedSelections.Select(
                    selection => selection.Ordinal))
            || !copiedTargets
                .Select(target => target.AssetId)
                .ToHashSet()
                .SetEquals(copiedSelections.Select(
                    selection => selection.AssetId))
            || copiedSelections.Any(selection =>
                !request.Selections.Any(expected =>
                    expected.AssetId == selection.AssetId
                    && expected.ExpectedMetadataVersion
                        == selection.ExpectedMetadataVersion
                    && expected.Locator
                        is AnalysisWholeAssetLocator)))
        {
            throw new ArgumentException(
                "Reviewed consent submission is inconsistent.");
        }

        Review = review;
        Request = request;
        Selections = Array.AsReadOnly(copiedSelections);
        Targets = Array.AsReadOnly(copiedTargets);
        ExpectedBinding = expectedBinding;
    }

    internal AnalysisConsentReview Review { get; }

    internal AnalysisConsentConfirmationRequest Request { get; }

    internal IReadOnlyList<LibrarySelectionEntry> Selections { get; }

    internal IReadOnlyList<AnalysisTargetIdentity> Targets { get; }

    internal AnalysisConsentExpectedSpaceBinding ExpectedBinding { get; }

    internal bool TryConsume() =>
        Interlocked.Exchange(ref _consumed, 1) == 0;
}

internal sealed record AnalysisConsentCommandPreview(
    AnalysisConsentReview Review,
    AnalysisConsentConfirmationRequest Request,
    IReadOnlyList<LibrarySelectionEntry> Selections,
    IReadOnlyList<AnalysisTargetIdentity> Targets,
    AnalysisConsentExpectedSpaceBinding ExpectedBinding);

internal sealed record AnalysisConsentPreviewAttempt(
    AnalysisConsentPreviewReadStatus Status,
    AnalysisConsentCommandPreview? Preview,
    string? ReasonCode,
    AnalysisConsentSourceDiagnostic? Diagnostic);

internal sealed record AnalysisConsentCommandExecution(
    AnalysisConsentCommandResult Result,
    AnalysisConsentSourceDiagnostic? Diagnostic);

internal sealed record AnalysisConsentCommandDiagnosticReport(
    Guid? OperationId,
    AnalysisConsentCommandStatus Status,
    string? ReasonCode,
    AnalysisConsentSourceDiagnostic Diagnostic);

internal interface IAnalysisConsentCommandDiagnosticReceiver
{
    ValueTask ReceiveAsync(AnalysisConsentCommandDiagnosticReport report);
}

internal sealed class EfAnalysisConsentCommandService
    : IAnalysisConsentCommandService
{
    private const string SourceIdentitySchema =
        "tracefold.analysis.consent-command-source.v1";
    private const string InvalidSelection =
        "analysis.consent.command.invalid_selection";
    private const string SpaceUnavailable =
        "analysis.consent.command.space_unavailable";
    private const string SpaceInvalid =
        "analysis.consent.command.space_invalid";
    private const string PreviewUnknown =
        "analysis.consent.command.preview_unknown";
    private const string CleanupUnknown =
        "analysis.consent.command.cleanup_unknown";
    private const string ReviewDeclined =
        "analysis.consent.command.review_declined";
    private const string ReviewInvalid =
        "analysis.consent.command.review_invalid";
    private const string ClockInvalid =
        "analysis.consent.command.clock_invalid";

    private readonly SpaceId _spaceId;
    private readonly IAnalysisGrantPersistenceSpaceGate _spaceGate;
    private readonly IAnalysisConsentReviewDialog _dialog;
    private readonly TimeProvider _timeProvider;
    private readonly EfAnalysisConsentSourceCoordinator _coordinator;
    private readonly IAnalysisConsentCommandDiagnosticReceiver
        _diagnosticReceiver;

    internal EfAnalysisConsentCommandService(
        SpaceId spaceId,
        IAnalysisGrantPersistenceSpaceGate spaceGate,
        IAnalysisConsentReviewDialog dialog,
        IAnalysisConsentCommandDiagnosticReceiver diagnosticReceiver,
        TimeProvider? timeProvider = null)
    {
        if (!spaceId.IsAssigned)
        {
            throw new ArgumentException(
                "An assigned consent space binding is required.",
                nameof(spaceId));
        }
        _spaceId = spaceId;
        _spaceGate = spaceGate
            ?? throw new ArgumentNullException(nameof(spaceGate));
        _dialog = dialog
            ?? throw new ArgumentNullException(nameof(dialog));
        _diagnosticReceiver = diagnosticReceiver
            ?? throw new ArgumentNullException(nameof(diagnosticReceiver));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _coordinator = new EfAnalysisConsentSourceCoordinator(
            spaceId,
            spaceGate,
            _timeProvider);
    }

    public async ValueTask<AnalysisConsentCommandResult>
        RequestConfirmationAsync(
            IReadOnlyList<LibrarySelectionEntry> selections,
            AnalysisConsentTimePolicy timePolicy,
            CancellationToken cancellationToken)
    {
        AnalysisConsentCommandExecution execution =
            await RequestConfirmationWithDiagnosticAsync(
                selections,
                timePolicy,
                cancellationToken);
        await TryDeliverDiagnosticAsync(execution).ConfigureAwait(false);
        return execution.Result;
    }

    internal async ValueTask<AnalysisConsentCommandExecution>
        RequestConfirmationWithDiagnosticAsync(
            IReadOnlyList<LibrarySelectionEntry> selections,
            AnalysisConsentTimePolicy timePolicy,
            CancellationToken cancellationToken)
    {
        if (!TryCopySelection(
                selections,
                out LibrarySelectionEntry[] copied)
            || timePolicy is null)
        {
            return CommandExecution(
                AnalysisConsentCommandStatus.Rejected,
                operationId: null,
                InvalidSelection);
        }

        Guid operationId = Guid.NewGuid();
        AnalysisConsentSourceKey source = DeriveSource(
            _spaceId.Value,
            copied);
        AnalysisConsentPreviewAttempt previewAttempt =
            await ReadPreviewAsync(
                operationId,
                source,
                copied,
                timePolicy,
                cancellationToken);
        if (previewAttempt.Status
                != AnalysisConsentPreviewReadStatus.Ready
            || previewAttempt.Preview
                is not AnalysisConsentCommandPreview preview)
        {
            return CommandExecution(
                previewAttempt.Status
                    == AnalysisConsentPreviewReadStatus.Rejected
                    ? AnalysisConsentCommandStatus.Rejected
                    : AnalysisConsentCommandStatus.Unknown,
                operationId,
                previewAttempt.ReasonCode ?? PreviewUnknown,
                previewAttempt.Diagnostic);
        }

        cancellationToken.ThrowIfCancellationRequested();
        AnalysisConsentReviewDecision decision;
        try
        {
            decision = await _dialog.ReviewAsync(
                preview.Review,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return CommandExecution(
                AnalysisConsentCommandStatus.Unknown,
                operationId,
                PreviewUnknown,
                new AnalysisConsentSourceDiagnostic(
                    PreviewUnknown,
                    exception,
                    Array.Empty<AnalysisConsentSourceCleanupFailure>()));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (decision == AnalysisConsentReviewDecision.Decline)
        {
            return CommandExecution(
                AnalysisConsentCommandStatus.Declined,
                operationId,
                ReviewDeclined);
        }
        if (decision != AnalysisConsentReviewDecision.Accept)
        {
            return CommandExecution(
                AnalysisConsentCommandStatus.Unknown,
                operationId,
                ReviewInvalid);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var submission = new AnalysisConsentReviewedSubmission(
            preview.Review,
            preview.Request,
            preview.Selections,
            preview.Targets,
            preview.ExpectedBinding);
        AnalysisConsentSourceCommitResult commit =
            await _coordinator.ConfirmReviewedAsync(
                submission,
                cancellationToken);
        return MapCommitResult(commit);
    }

    private async ValueTask<AnalysisConsentPreviewAttempt>
        ReadPreviewAsync(
            Guid operationId,
            AnalysisConsentSourceKey source,
            IReadOnlyList<LibrarySelectionEntry> selections,
            AnalysisConsentTimePolicy timePolicy,
            CancellationToken cancellationToken)
    {
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        IDbContextTransaction? transaction = null;
        Exception? primaryCause = null;
        var cleanupFailures =
            new List<AnalysisConsentSourceCleanupFailure>(3);
        AnalysisConsentCommandPreview? preview = null;
        AnalysisConsentPreviewReadStatus failureStatus =
            AnalysisConsentPreviewReadStatus.Unknown;
        string? failureCode = null;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await _spaceGate.AcquireAsync(
                    _spaceId,
                    cancellationToken);
            spaceUse = access.Value;
            if (access.Status
                != AnalysisGrantPersistenceGateStatus.Verified)
            {
                failureStatus =
                    AnalysisConsentPreviewReadStatus.Unknown;
                failureCode =
                    access.ReasonCode ?? SpaceUnavailable;
            }
            else if (spaceUse is null || !ValidSpaceUse(spaceUse))
            {
                failureStatus =
                    AnalysisConsentPreviewReadStatus.Unknown;
                failureCode = SpaceInvalid;
            }
            else
            {
                contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;
                transaction =
                    await context.Database.BeginTransactionAsync(
                        cancellationToken);
                AnalysisConsentCurrentReviewRead current =
                    await AnalysisConsentCommandPreviewReader.ReadAsync(
                        context,
                        source,
                        selections,
                        cancellationToken);
                if (current.Status
                    != AnalysisConsentPreviewReadStatus.Ready
                    || current.GenerationRead.Generation
                        is not AnalysisGrantSourceGeneration generation)
                {
                    failureStatus = current.Status;
                    failureCode =
                        current.ReasonCode ?? PreviewUnknown;
                    primaryCause = current.PrimaryCause;
                }
                else
                {
                    DateTimeOffset observedAtUtc =
                        _timeProvider.GetUtcNow();
                    if (observedAtUtc == default
                        || observedAtUtc.Offset != TimeSpan.Zero)
                    {
                        failureCode = ClockInvalid;
                    }
                    else
                    {
                        AnalysisConsentSourceHead? head =
                            current.HeadRead.Head;
                        long expectedAuthorizationRevision =
                            head?.AuthorizationRevision ?? 0;
                        var request =
                            new AnalysisConsentConfirmationRequest(
                                operationId,
                                source,
                                expectedAuthorizationRevision,
                                generation,
                                selections.Select(selection =>
                                    new AnalysisConsentSelectionExpectation(
                                        selection.AssetId,
                                        selection.ExpectedMetadataVersion,
                                        AnalysisWholeAssetLocator
                                            .Instance)),
                                [AnalysisCapability.MetadataRuleCandidates],
                                timePolicy);
                        AnalysisConsentConfirmationDecision decision =
                            AnalysisConsentSourceRules.Confirm(
                                request,
                                AnalysisConsentOperationReadResult
                                    .KnownAbsent(),
                                current.GenerationRead,
                                current.HeadRead,
                                current.Targets,
                                observedAtUtc);
                        if (decision.Status
                            != AnalysisConsentConfirmationStatus.Apply)
                        {
                            failureStatus =
                                decision.Status
                                    == AnalysisConsentConfirmationStatus
                                        .Unknown
                                    ? AnalysisConsentPreviewReadStatus.Unknown
                                    : AnalysisConsentPreviewReadStatus
                                        .Rejected;
                            failureCode =
                                decision.ReasonCode
                                ?? AnalysisConsentSourceCode.Unknown;
                        }
                        else
                        {
                            var review = new AnalysisConsentReview(
                                operationId,
                                source,
                                expectedAuthorizationRevision,
                                generation,
                                head?.State,
                                current.ReviewTargets,
                                timePolicy,
                                observedAtUtc);
                            var expectedBinding =
                                new AnalysisConsentExpectedSpaceBinding(
                                    _spaceId.Value,
                                    spaceUse.Context.DataRoot.Identity,
                                    spaceUse.Context.DescriptorSha256,
                                    spaceUse.DatabaseIdentity);
                            preview = new(
                                review,
                                request,
                                Array.AsReadOnly(selections.ToArray()),
                                current.Targets,
                                expectedBinding);
                        }
                    }
                }
            }
        }
        catch (Exception exception)
        {
            primaryCause = exception;
            failureCode = PreviewUnknown;
        }
        finally
        {
            await TryDisposeAsync(
                transaction,
                AnalysisConsentSourceCleanupStage.Transaction,
                cleanupFailures);
            await TryDisposeAsync(
                contextUse,
                AnalysisConsentSourceCleanupStage.ContextUse,
                cleanupFailures);
            await TryDisposeAsync(
                spaceUse,
                AnalysisConsentSourceCleanupStage.SpaceUse,
                cleanupFailures);
        }

        if (primaryCause is OperationCanceledException
            && cancellationToken.IsCancellationRequested
            && cleanupFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(primaryCause).Throw();
        }
        if (cleanupFailures.Count > 0)
        {
            Exception primaryCleanupCause =
                primaryCause ?? cleanupFailures[0].Cause;
            string primaryCode = failureCode ?? CleanupUnknown;
            IReadOnlyList<AnalysisConsentSourceCleanupFailure> secondaryFailures =
                primaryCause is null
                    ? Array.AsReadOnly(
                        cleanupFailures.Skip(1).ToArray())
                    : Array.AsReadOnly(cleanupFailures.ToArray());
            return new(
                AnalysisConsentPreviewReadStatus.Unknown,
                null,
                failureCode ?? CleanupUnknown,
                new AnalysisConsentSourceDiagnostic(
                    primaryCode,
                    primaryCleanupCause,
                    secondaryFailures));
        }
        if (primaryCause is not null)
        {
            string reasonCode = failureCode ?? PreviewUnknown;
            return new(
                AnalysisConsentPreviewReadStatus.Unknown,
                null,
                reasonCode,
                new AnalysisConsentSourceDiagnostic(
                    reasonCode,
                    primaryCause,
                    Array.Empty<AnalysisConsentSourceCleanupFailure>()));
        }
        if (preview is not null)
        {
            return new(
                AnalysisConsentPreviewReadStatus.Ready,
                preview,
                ReasonCode: null,
                Diagnostic: null);
        }
        string failureReason = failureCode ?? PreviewUnknown;
        return new(
            failureStatus,
            null,
            failureReason,
            new AnalysisConsentSourceDiagnostic(
                failureReason,
                null,
                Array.Empty<AnalysisConsentSourceCleanupFailure>()));
    }

    private bool ValidSpaceUse(IAnalysisGrantPersistenceSpaceUse use)
    {
        SpaceContext context = use.Context;
        IRootClaimLease lease = use.ManagedLease;
        return context.SpaceId == _spaceId
            && use.DatabaseIdentity is not null
            && lease.Context.SpaceId == _spaceId
            && lease.Reference.SpaceId == _spaceId
            && lease.Context.DescriptorSha256
                == context.DescriptorSha256
            && lease.Reference.RootIdentity
                == context.DataRoot.Identity;
    }

    private async ValueTask TryDeliverDiagnosticAsync(
        AnalysisConsentCommandExecution execution)
    {
        if (execution.Diagnostic
                is not AnalysisConsentSourceDiagnostic diagnostic)
        {
            return;
        }
        try
        {
            await _diagnosticReceiver.ReceiveAsync(
                new AnalysisConsentCommandDiagnosticReport(
                    execution.Result.OperationId,
                    execution.Result.Status,
                    execution.Result.ReasonCode,
                    diagnostic)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Diagnostic delivery is out-of-band and cannot change the
            // business outcome, including an already committed result.
        }
    }

    private static async ValueTask TryDisposeAsync(
        IAsyncDisposable? disposable,
        AnalysisConsentSourceCleanupStage stage,
        ICollection<AnalysisConsentSourceCleanupFailure> failures)
    {
        if (disposable is null)
        {
            return;
        }
        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(
                new AnalysisConsentSourceCleanupFailure(
                    stage,
                    exception));
        }
    }

    private static bool TryCopySelection(
        IReadOnlyList<LibrarySelectionEntry>? selections,
        out LibrarySelectionEntry[] copied)
    {
        copied = [];
        if (selections is null)
        {
            return false;
        }

        LibrarySelectionEntry[] snapshot;
        try
        {
            snapshot = selections.ToArray();
        }
        catch (Exception)
        {
            return false;
        }

        if (snapshot.Length == 0
            || snapshot.Any(selection => selection is null
                || selection.AssetId == Guid.Empty
                || selection.ExpectedMetadataVersion < 0
                || selection.Ordinal < 0)
            || snapshot.Select(selection => selection.AssetId)
                .Distinct().Count() != snapshot.Length
            || snapshot.Select(selection => selection.Ordinal)
                .Distinct().Count() != snapshot.Length)
        {
            return false;
        }
        copied = snapshot
            .OrderBy(selection => selection.Ordinal)
            .ToArray();
        return true;
    }

    private static AnalysisConsentSourceKey DeriveSource(
        Guid spaceId,
        IReadOnlyList<LibrarySelectionEntry> selections)
    {
        AnalysisCanonicalValue[] entries = selections
            .OrderBy(selection => selection.AssetId)
            .Select(selection =>
                AnalysisCanonicalValue.FromObject(
                [
                    new(
                        "assetId",
                        AnalysisCanonicalValue.FromString(
                            selection.AssetId.ToString("N"))),
                    new(
                        "locatorKind",
                        AnalysisCanonicalValue.FromString(
                            AnalysisLocatorKind.WholeAsset.ToString()))
                ]))
            .ToArray();
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "capabilities",
                    AnalysisCanonicalValue.FromArray(
                    [
                        AnalysisCanonicalValue.FromString(
                            AnalysisCapability.MetadataRuleCandidates
                                .ToString())
                    ])),
                new(
                    "entries",
                    AnalysisCanonicalValue.FromArray(entries)),
                new(
                    "schemaVersion",
                    AnalysisCanonicalValue.FromInteger(
                        AnalysisConsentScope.CurrentSchemaVersion)),
                new(
                    "sourceKind",
                    AnalysisCanonicalValue.FromString(
                        AnalysisGrantSourceKind.ExplicitAssetSelection
                            .ToString())),
                new(
                    "spaceId",
                    AnalysisCanonicalValue.FromString(
                        spaceId.ToString("N")))
            ]));
        string digest = AnalysisCanonicalJson.ComputeSha256(
            $"{SourceIdentitySchema}\n{canonical}");
        return AnalysisConsentSourceKey.Create(
            spaceId,
            AnalysisGrantSourceKind.ExplicitAssetSelection,
            $"consent-command-v1-{digest}");
    }

    private static AnalysisConsentCommandExecution MapCommitResult(
        AnalysisConsentSourceCommitResult result) =>
        new(
            result.Status switch
            {
                AnalysisConsentSourceCommitStatus.Committed =>
                    new AnalysisConsentCommandResult(
                        AnalysisConsentCommandStatus.Committed,
                        result.OperationId,
                        result.Receipt,
                        ReasonCode: null),
                AnalysisConsentSourceCommitStatus.HistoricalReplay =>
                    new AnalysisConsentCommandResult(
                        AnalysisConsentCommandStatus.HistoricalReplay,
                        result.OperationId,
                        result.Receipt,
                        ReasonCode: null),
                AnalysisConsentSourceCommitStatus.Rejected =>
                    CommandResult(
                        AnalysisConsentCommandStatus.Rejected,
                        result.OperationId,
                        result.ReasonCode
                            ?? AnalysisConsentSourceCode.Unknown),
                _ => CommandResult(
                    AnalysisConsentCommandStatus.Unknown,
                    result.OperationId,
                    result.ReasonCode ?? PreviewUnknown)
            },
            result.Diagnostic);

    private static AnalysisConsentCommandExecution CommandExecution(
        AnalysisConsentCommandStatus status,
        Guid? operationId,
        string? reasonCode,
        AnalysisConsentSourceDiagnostic? diagnostic = null) =>
        new(
            CommandResult(status, operationId, reasonCode),
            diagnostic);

    private static AnalysisConsentCommandResult CommandResult(
        AnalysisConsentCommandStatus status,
        Guid? operationId,
        string? reasonCode) =>
        new(status, operationId, null, reasonCode);
}
