using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Software.Launch;

namespace TraceFold.Media.Application.LibraryLifecycle;

/// <summary>Policy/optimistic review only. The trusted store supplies all atomic admission and persistence.</summary>
public sealed class LibraryLifecycleService(
    ILibraryLifecycleStore store,
    ISoftwareLaunchLedgerReader? softwareLaunchLedger = null) :
    ILibraryLifecycleService,
    ILibraryLifecycleHistoryService
{
    public const int MaximumHistoryEntries = 50;
    private readonly ILibraryLifecycleStore _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<LibraryLifecycleHostScope> GetScopeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LibraryLifecycleHostScope scope = await Read(() => _store.GetScopeAsync(cancellationToken),
            LibraryLifecyclePhase.Scope, Guid.Empty, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return scope ?? throw Contract(LibraryLifecyclePhase.Scope, Guid.Empty);
    }

    public async Task<LibraryLifecycleResult> PreviewAsync(LibraryLifecycleRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidRequest(request)) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.InvalidRequest);
        LibraryLifecycleHostScope scope = await GetScopeAsync(cancellationToken);
        if (!ReferenceEquals(scope, request.ExpectedScope)) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.WrongScope);
        LibraryLifecycleRecordedOperation? recorded = await FindOperation(request.OperationId, cancellationToken);
        if (recorded is not null)
            return SameRequestPayload(recorded.Intent.Request, request) ? Committed(recorded)
                : Result(LibraryLifecycleStatus.OperationConflict, LibraryLifecycleCode.OperationConflict);
        cancellationToken.ThrowIfCancellationRequested();
        LibraryLifecycleSnapshot? current = await Inspect(request.AssetId, scope, request.OperationId, cancellationToken);
        if (current is null) return Result(LibraryLifecycleStatus.NotFound, LibraryLifecycleCode.NotFound);
        LibraryLifecycleResult? denied = Evaluate(request, current);
        if (denied is not null) return denied;
        denied = await CheckSoftwareLaunchesAsync(request, current, cancellationToken);
        if (denied is not null) return denied;
        return new(LibraryLifecycleStatus.Ready, new(request, current.Binding, current.State, Target(request.Action)), null, []);
    }

    public async Task<LibraryLifecycleResult> CommitAsync(LibraryLifecyclePreview preview, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidPreview(preview)) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.InvalidRequest);
        LibraryLifecycleRequest request = preview.Request;
        LibraryLifecycleHostScope scope = await GetScopeAsync(cancellationToken);
        if (!ReferenceEquals(scope, request.ExpectedScope)) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.WrongScope);
        LibraryLifecycleRecordedOperation? recorded = await FindOperation(request.OperationId, cancellationToken);
        if (recorded is not null)
            return SameIntentPayload(recorded.Intent, preview) ? Committed(recorded)
                : Result(LibraryLifecycleStatus.OperationConflict, LibraryLifecycleCode.OperationConflict);
        cancellationToken.ThrowIfCancellationRequested();
        LibraryLifecycleSnapshot? current = await Inspect(request.AssetId, scope, request.OperationId, cancellationToken);
        if (current is null) return Result(LibraryLifecycleStatus.NotFound, LibraryLifecycleCode.NotFound);
        LibraryLifecycleResult? denied = Evaluate(request, current);
        if (denied is not null) return denied;
        if (current.State != preview.FromState) return Result(LibraryLifecycleStatus.VersionConflict, LibraryLifecycleCode.StaleVersion);
        if (current.Binding.Content != preview.Binding.Content)
            return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ContentChanged);
        if (current.Binding.StorageRoot != preview.Binding.StorageRoot
            || current.Binding.NormalizedRelativePath != preview.Binding.NormalizedRelativePath)
            return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.PathChanged);
        denied = await CheckSoftwareLaunchesAsync(request, current, cancellationToken);
        if (denied is not null) return denied;
        cancellationToken.ThrowIfCancellationRequested();

        LibraryLifecycleStoreResult outcome;
        try { outcome = await _store.TryCommitAsync(preview, cancellationToken); }
        catch (LibraryLifecycleServiceException error) when (error.Phase == LibraryLifecyclePhase.Commit
            && error.CommitKnowledge == LibraryLifecycleCommitKnowledge.Committed
            && error.OperationId == request.OperationId && error.Operation is { } operation && ValidOperation(operation)
            && SameIntentPayload(operation.Intent, preview))
        { throw; }
        catch (Exception error)
        {
            // The call may have committed before an acknowledgement/cancel or
            // cleanup failed. Never claim rollback or automatically retry it.
            throw new LibraryLifecycleServiceException(LibraryLifecycleCode.StoreFailed, LibraryLifecyclePhase.Commit,
                request.OperationId, LibraryLifecycleCommitKnowledge.Unknown, error,
                (error as LibraryLifecycleServiceException)?.Operation,
                (error as LibraryLifecycleServiceException)?.CleanupFailures);
        }
        if (outcome is null || outcome.Issues is null || !Enum.IsDefined(outcome.Status))
            throw Contract(LibraryLifecyclePhase.Commit, request.OperationId, LibraryLifecycleCommitKnowledge.Unknown);
        if (outcome.Status == LibraryLifecycleStatus.Committed)
        {
            if (outcome.Operation is not { } operation || !ValidOperation(operation) || !SameIntentPayload(operation.Intent, preview))
                throw Contract(LibraryLifecyclePhase.Commit, request.OperationId, LibraryLifecycleCommitKnowledge.Unknown, outcome.Operation);
            // Acknowledged commit is still Committed when the token was cancelled afterwards.
            return new(LibraryLifecycleStatus.Committed, null, operation, Array.AsReadOnly(outcome.Issues.ToArray()));
        }
        if (outcome.Operation is not null || outcome.Status == LibraryLifecycleStatus.Ready)
            throw Contract(LibraryLifecyclePhase.Commit, request.OperationId, LibraryLifecycleCommitKnowledge.Unknown, outcome.Operation);
        return new(outcome.Status, null, null, Array.AsReadOnly(outcome.Issues.ToArray()));
    }

    public async Task<LibraryLifecycleResult> GetOperationAsync(LibraryLifecycleHostScope expectedScope, Guid operationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedScope is null || operationId == Guid.Empty) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.InvalidRequest);
        if (!ReferenceEquals(await GetScopeAsync(cancellationToken), expectedScope))
            return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.WrongScope);
        LibraryLifecycleRecordedOperation? operation = await FindOperation(operationId, cancellationToken);
        return operation is null ? Result(LibraryLifecycleStatus.NotFound, LibraryLifecycleCode.NotFound) : Committed(operation);
    }

    public async Task<LibraryLifecycleHistoryPage> GetHistoryAsync(
        Guid assetId,
        int limit,
        CancellationToken cancellationToken) =>
        await GetHistoryAsync(
            assetId,
            limit,
            after: null,
            cancellationToken);

    public async Task<LibraryLifecycleHistoryPage> GetHistoryAsync(
        Guid assetId,
        int limit,
        LibraryLifecycleHistoryCursor? after,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (assetId == Guid.Empty
            || limit is < 1 or > MaximumHistoryEntries
            || after is
            {
                OperationIdText: null
            })
        {
            throw new ArgumentException(
                LibraryLifecycleCode.InvalidRequest);
        }

        LibraryLifecycleHostScope currentScope =
            await GetScopeAsync(cancellationToken);
        if (_store is not ILibraryLifecycleHistoryStore historyStore)
        {
            throw new LibraryLifecycleServiceException(
                LibraryLifecycleCode.StoreContract,
                LibraryLifecyclePhase.ReadOperation,
                Guid.Empty,
                LibraryLifecycleCommitKnowledge.NotAttempted,
                new NotSupportedException(
                    "library.lifecycle.history_not_supported"));
        }

        LibraryLifecycleHistoryPage page =
            await Read(
                () => historyStore.ReadHistoryAsync(
                    assetId,
                    limit,
                    after,
                    cancellationToken),
                LibraryLifecyclePhase.ReadOperation,
                Guid.Empty,
                cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (page is null
            || page.Scope is null
            || page.Entries is null
            || page.InvalidReceiptCount < 0
            || page.InvalidReceiptCount > limit
            || page.Entries.Count > limit
            || page.HasMore != (page.NextCursor is not null)
            || page.NextCursor is
            {
                OperationIdText: null
            }
            || !ReferenceEquals(page.Scope, currentScope)
            || page.Entries.Any(entry =>
                entry is null
                || entry.OperationId == Guid.Empty
                || !Enum.IsDefined(entry.Action)
                || !Enum.IsDefined(entry.FromState)
                || !Enum.IsDefined(entry.TargetState)
                || entry.FromState == entry.TargetState
                || entry.LifecycleVersion <= 0
                || entry.RecordedAtUtc == default
                || entry.RecordedAtUtc.Offset != TimeSpan.Zero))
        {
            throw Contract(
                LibraryLifecyclePhase.ReadOperation,
                Guid.Empty);
        }

        return page with
        {
            Entries = Array.AsReadOnly(page.Entries.ToArray())
        };
    }

    private async Task<LibraryLifecycleRecordedOperation?> FindOperation(Guid id, CancellationToken token)
    {
        LibraryLifecycleRecordedOperation? operation = await Read(() => _store.FindOperationAsync(id, token),
            LibraryLifecyclePhase.ReadOperation, id, token);
        if (operation is not null && (!ValidOperation(operation) || operation.Intent.Request.OperationId != id))
            throw Contract(LibraryLifecyclePhase.ReadOperation, id);
        return operation;
    }

    private async Task<LibraryLifecycleSnapshot?> Inspect(Guid id, LibraryLifecycleHostScope scope, Guid operationId, CancellationToken token)
    {
        LibraryLifecycleSnapshot? item = await Read(() => _store.InspectAsync(id, token), LibraryLifecyclePhase.Inspect, operationId, token);
        token.ThrowIfCancellationRequested();
        if (item is not null && (!ValidBinding(item.Binding) || item.Binding.AssetId != id
            || !ReferenceEquals(item.Binding.Scope, scope) || !Enum.IsDefined(item.State)
            || !Enum.IsDefined(item.Access) || !Enum.IsDefined(item.ContentState) || !Enum.IsDefined(item.PathState)
            || item.Blockers is null || item.Blockers.Any(block => block is null || !Enum.IsDefined(block.Kind)
                || !Enum.IsDefined(block.StorageRoot) || block.Id == Guid.Empty
                || block.AssetId == Guid.Empty || block.NormalizedRelativePath is not null && string.IsNullOrWhiteSpace(block.NormalizedRelativePath)
                || block.AssetId is null && block.NormalizedRelativePath is null)))
            throw Contract(LibraryLifecyclePhase.Inspect, operationId);
        return item;
    }

    private static LibraryLifecycleResult? Evaluate(LibraryLifecycleRequest request, LibraryLifecycleSnapshot item)
    {
        if (item.Binding.StorageRoot == LibraryStorageRoot.Software && !item.SoftwarePackageSupported)
            return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.UnsupportedStorage);
        if (request.ExpectedMetadataVersion != item.Binding.MetadataVersion
            || request.ExpectedLifecycleVersion != item.Binding.LifecycleVersion)
            return Result(LibraryLifecycleStatus.VersionConflict, LibraryLifecycleCode.StaleVersion);
        if (!Allowed(item.State, request.Action)) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.InvalidTransition);
        if (item.Access == LibraryLifecycleAccess.Unknown) return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.AccessUnknown);
        if (item.Access == LibraryLifecycleAccess.Denied) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.AccessDenied);
        if (!item.BlockersKnown) return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.BlockersUnknown);
        LibraryLifecycleBlocker[] relevant = item.Blockers.Where(block => block.AssetId == request.AssetId
            || (block.StorageRoot == item.Binding.StorageRoot
                && StringComparer.Ordinal.Equals(block.NormalizedRelativePath, item.Binding.NormalizedRelativePath))).ToArray();
        if (relevant.Length > 0) return new(LibraryLifecycleStatus.Blocked, null, null,
            Array.AsReadOnly(relevant.Select(block => new LibraryLifecycleIssue(LibraryLifecycleCode.ActiveWork, block)).ToArray()));
        if (item.PathState == LibraryLifecyclePathState.Unknown) return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.PathUnknown);
        if (item.PathState != LibraryLifecyclePathState.ReservedForAsset || item.PathOwnerAssetId != request.AssetId)
            return Result(LibraryLifecycleStatus.Blocked, item.PathState == LibraryLifecyclePathState.OccupiedByAnother
                ? LibraryLifecycleCode.PathOccupied : LibraryLifecycleCode.PathChanged);
        if (item.ContentState == LibraryLifecycleContentState.Changed)
            return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ContentChanged);
        if (item.Binding.Content is null || item.ContentState == LibraryLifecycleContentState.Unknown)
            return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.ContentUnknown);
        if (request.Action == LibraryLifecycleAction.Restore)
        {
            if (item.ContentState == LibraryLifecycleContentState.Missing)
                return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.ContentMissing);
        }
        return null;
    }

    private async Task<LibraryLifecycleResult?> CheckSoftwareLaunchesAsync(LibraryLifecycleRequest request,
        LibraryLifecycleSnapshot before, CancellationToken token)
    {
        if (before.Binding.StorageRoot != LibraryStorageRoot.Software) return null;
        // Existing unsupported/capability policy ran first. No fake empty reader
        // is supplied when a Host has not wired the real same-DB reader.
        if (softwareLaunchLedger is null)
            return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.SoftwareLaunchUnknown);
        var query = new SoftwareLaunchLedgerActivityQuery(request.AssetId, request.AssetId);
        SoftwareLaunchLedgerActivityObservation observation;
        try { observation = await softwareLaunchLedger.ReadNonterminalAsync(query, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception primary)
        {
            // Never convert a producer's close-unknown/retained DB owner into an
            // empty success. Keep its exact typed failure reachable; that producer
            // remains responsible for the actual same-Host close chain.
            throw new LibraryLifecycleServiceException(LibraryLifecycleCode.SoftwareLaunchUnknown,
                LibraryLifecyclePhase.Inspect, request.OperationId, LibraryLifecycleCommitKnowledge.NotAttempted, primary);
        }
        token.ThrowIfCancellationRequested();
        SoftwareLaunchLedgerBlockerProjection projected = SoftwareLaunchLedgerBlockerProjector.Project(observation, query);
        if (projected.State == SoftwareLaunchLedgerActivityState.Unknown)
            return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.SoftwareLaunchUnknown);
        if (projected.PreventsNormalCompletion)
            return new(LibraryLifecycleStatus.Blocked, null, null, projected.Blockers.Select(blocker =>
                new LibraryLifecycleIssue(LibraryLifecycleCode.SoftwareLaunchActive, SoftwareLaunchId: blocker.LaunchId)).ToArray());

        // The asynchronous ledger read is not a scope/version reservation. Check
        // the SAME Host observation and all actual binding values again.
        if (!ReferenceEquals(await GetScopeAsync(token), request.ExpectedScope))
            return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.WrongScope);
        LibraryLifecycleSnapshot? after = await Inspect(request.AssetId, request.ExpectedScope, request.OperationId, token);
        if (after is null) return Result(LibraryLifecycleStatus.NotFound, LibraryLifecycleCode.NotFound);
        if (after.Binding != before.Binding || after.State != before.State)
            return Result(LibraryLifecycleStatus.VersionConflict, LibraryLifecycleCode.StaleVersion);
        // A launch may still arrive AFTER this check. The production Store MUST
        // repeat the ledger guard in its final mutation transaction/CAS.
        return Evaluate(request, after);
    }

    private static bool ValidRequest(LibraryLifecycleRequest? request) => request is not null && request.ExpectedScope is not null
        && request.OperationId != Guid.Empty && request.AssetId != Guid.Empty && Enum.IsDefined(request.Action)
        && request.ExpectedMetadataVersion >= 0 && request.ExpectedLifecycleVersion is > 0 and < long.MaxValue;
    private static bool ValidBinding(LibraryLifecycleBinding? binding) => binding is not null && binding.Scope is not null
        && binding.AssetId != Guid.Empty && binding.MetadataVersion >= 0 && binding.LifecycleVersion > 0
        && Enum.IsDefined(binding.StorageRoot)
        && (binding.Content is null || (binding.StorageRoot == LibraryStorageRoot.Software
            ? binding.Content.MediaKind == MediaKind.Software && binding.Content.EntryKind == LibraryAssetEntryKind.SoftwarePackage
            : binding.Content.MediaKind != MediaKind.Software && binding.Content.EntryKind != LibraryAssetEntryKind.SoftwarePackage))
        && (binding.Content is null || ValidContent(binding.Content))
        && !string.IsNullOrWhiteSpace(binding.NormalizedRelativePath);
    private static bool ValidContent(LibraryLifecycleContentIdentity content) => Enum.IsDefined(content.MediaKind)
        && Enum.IsDefined(content.EntryKind) && content.Length >= 0 && content.Sha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit)
        && (content.EntryKind != LibraryAssetEntryKind.ImageDirectory || content.MediaKind == MediaKind.Comic)
        && (content.EntryKind != LibraryAssetEntryKind.SoftwarePackage || content.MediaKind == MediaKind.Software)
        && (content.MediaKind != MediaKind.Software || content.EntryKind == LibraryAssetEntryKind.SoftwarePackage)
        && (content.MediaKind == MediaKind.Comic
            ? content.SourceVersionId.HasValue && content.SourceVersionId != Guid.Empty : content.SourceVersionId is null);
    private static bool ValidPreview(LibraryLifecyclePreview? preview) => preview is not null && ValidRequest(preview.Request)
        && ValidBinding(preview.Binding) && preview.Binding.Content is not null
        && ReferenceEquals(preview.Binding.Scope, preview.Request.ExpectedScope)
        && preview.Binding.AssetId == preview.Request.AssetId && preview.Binding.MetadataVersion == preview.Request.ExpectedMetadataVersion
        && preview.Binding.LifecycleVersion == preview.Request.ExpectedLifecycleVersion && Allowed(preview.FromState, preview.Request.Action)
        && preview.TargetState == Target(preview.Request.Action);
    private static bool ValidOperation(LibraryLifecycleRecordedOperation operation) => operation is not null && ValidPreview(operation.Intent)
        && ValidBinding(operation.ResultBinding)
        && operation.ResultBinding == (operation.Intent.Binding with { LifecycleVersion = operation.Intent.Binding.LifecycleVersion + 1 });

    // Historical payload equality is not admission. Live scope reference checks
    // above remain mandatory; never substitute the current epoch/object into a
    // decoded receipt merely to make its reference graph match a current caller.
    private static bool SameScopePayload(LibraryLifecycleHostScope first, LibraryLifecycleHostScope second) =>
        first.IdentityState == second.IdentityState && first.SpaceId == second.SpaceId && first.SessionEpoch == second.SessionEpoch;
    private static bool SameRequestPayload(LibraryLifecycleRequest first, LibraryLifecycleRequest second) =>
        SameScopePayload(first.ExpectedScope, second.ExpectedScope) && first.OperationId == second.OperationId
        && first.AssetId == second.AssetId && first.Action == second.Action
        && first.ExpectedMetadataVersion == second.ExpectedMetadataVersion && first.ExpectedLifecycleVersion == second.ExpectedLifecycleVersion;
    private static bool SameIntentPayload(LibraryLifecyclePreview first, LibraryLifecyclePreview second) =>
        SameRequestPayload(first.Request, second.Request) && SameScopePayload(first.Binding.Scope, second.Binding.Scope)
        && first.Binding.AssetId == second.Binding.AssetId && first.Binding.MetadataVersion == second.Binding.MetadataVersion
        && first.Binding.LifecycleVersion == second.Binding.LifecycleVersion && first.Binding.Content == second.Binding.Content
        && first.Binding.StorageRoot == second.Binding.StorageRoot
        && first.Binding.NormalizedRelativePath == second.Binding.NormalizedRelativePath
        && first.FromState == second.FromState && first.TargetState == second.TargetState;
    private static LibraryLifecycleState Target(LibraryLifecycleAction action) => action switch
    {
        LibraryLifecycleAction.Archive => LibraryLifecycleState.Archived,
        LibraryLifecycleAction.Remove => LibraryLifecycleState.Removed,
        LibraryLifecycleAction.Restore => LibraryLifecycleState.Active,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
    private static bool Allowed(LibraryLifecycleState state, LibraryLifecycleAction action) => action switch
    {
        LibraryLifecycleAction.Archive => state == LibraryLifecycleState.Active,
        LibraryLifecycleAction.Remove => state is LibraryLifecycleState.Active or LibraryLifecycleState.Archived,
        LibraryLifecycleAction.Restore => state is LibraryLifecycleState.Archived or LibraryLifecycleState.Removed,
        _ => false
    };

    private static async Task<T> Read<T>(Func<Task<T>> action, LibraryLifecyclePhase phase, Guid operationId, CancellationToken token)
    {
        try { return await action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (LibraryLifecycleServiceException) { throw; }
        catch (Exception error)
        { throw new LibraryLifecycleServiceException(LibraryLifecycleCode.StoreFailed, phase, operationId,
            LibraryLifecycleCommitKnowledge.NotAttempted, error); }
    }
    private static LibraryLifecycleServiceException Contract(LibraryLifecyclePhase phase, Guid operationId,
        LibraryLifecycleCommitKnowledge knowledge = LibraryLifecycleCommitKnowledge.NotAttempted,
        LibraryLifecycleRecordedOperation? operation = null) => new(LibraryLifecycleCode.StoreContract, phase, operationId,
            knowledge, new InvalidOperationException(LibraryLifecycleCode.StoreContract), operation);
    private static LibraryLifecycleResult Result(LibraryLifecycleStatus status, string code) =>
        new(status, null, null, Array.AsReadOnly(new[] { new LibraryLifecycleIssue(code) }));
    private static LibraryLifecycleResult Committed(LibraryLifecycleRecordedOperation operation) =>
        new(LibraryLifecycleStatus.Committed, null, operation, []);
}
