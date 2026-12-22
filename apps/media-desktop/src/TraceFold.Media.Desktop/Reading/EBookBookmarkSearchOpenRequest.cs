namespace TraceFold.Media.Desktop.Reading;

public readonly record struct EBookBookmarkSearchLibraryContext(
    int SelectedCount,
    Guid? SingleSelectedAssetId,
    long UserSelectionGeneration)
{
    public bool HasNoSelection => SelectedCount == 0;

    public bool IsSingleSelection => SelectedCount == 1;

    public bool IsBatchSelection => SelectedCount > 1;

    public bool IsValid =>
        UserSelectionGeneration >= 0
        && SelectedCount switch
        {
            < 0 => false,
            0 => SingleSelectedAssetId is null,
            1 => SingleSelectedAssetId is Guid assetId
                && assetId != Guid.Empty,
            _ => SingleSelectedAssetId is null
        };

    internal bool MatchesExactly(
        EBookBookmarkSearchLibraryContext other) =>
        SelectedCount == other.SelectedCount
        && SingleSelectedAssetId == other.SingleSelectedAssetId
        && UserSelectionGeneration == other.UserSelectionGeneration;

    internal bool IsSingleSelectionFor(Guid assetId) =>
        IsValid
        && SelectedCount == 1
        && SingleSelectedAssetId == assetId;
}

public enum EBookBookmarkSearchOpenStartStatus
{
    Started,
    Canceled,
    PanelCollapsed,
    HitUnavailable,
    SearchInProgress,
    InvalidSelectionContext,
    BatchSelectionUnsupported,
    AlreadyOpening
}

public readonly record struct EBookBookmarkSearchOpenStart(
    EBookBookmarkSearchOpenStartStatus Status,
    EBookBookmarkSearchOpenRequest? Request)
{
    public bool Succeeded =>
        Status == EBookBookmarkSearchOpenStartStatus.Started
        && Request is not null;
}

internal enum EBookBookmarkSearchOpenPhase
{
    Validating,
    SelectingTarget,
    TargetSelected,
    OpeningReader,
    Completed,
    Canceled
}

public sealed class EBookBookmarkSearchOpenRequest : IDisposable
{
    private readonly object _gate = new();
    private readonly EBookBookmarkOpenScope _scope;
    private EBookBookmarkSearchOpenPhase _phase =
        EBookBookmarkSearchOpenPhase.Validating;
    private bool _hitRevalidated;

    internal EBookBookmarkSearchOpenRequest(
        EBookBookmarkSearchHitViewModel hit,
        EBookBookmarkSearchLibraryContext startingContext,
        long scopeGeneration,
        CancellationToken pageCancellation)
    {
        Hit = hit ?? throw new ArgumentNullException(nameof(hit));
        StartingContext = startingContext;
        ScopeGeneration = scopeGeneration;
        _scope = new EBookBookmarkOpenScope(pageCancellation);
        SearchToken = _scope.SearchToken;
    }

    public EBookBookmarkSearchHitViewModel Hit { get; }

    public CancellationToken SearchToken { get; }

    internal EBookBookmarkSearchLibraryContext StartingContext { get; }

    internal long ScopeGeneration { get; }

    internal EBookBookmarkSearchOpenPhase Phase
    {
        get
        {
            lock (_gate)
            {
                return _phase;
            }
        }
    }

    internal bool CanRevalidate
    {
        get
        {
            lock (_gate)
            {
                return _phase is EBookBookmarkSearchOpenPhase.Validating
                    or EBookBookmarkSearchOpenPhase.TargetSelected;
            }
        }
    }

    internal bool IsFinished
    {
        get
        {
            lock (_gate)
            {
                return _phase is EBookBookmarkSearchOpenPhase.Completed
                    or EBookBookmarkSearchOpenPhase.Canceled;
            }
        }
    }

    internal bool CanAcceptContext(
        EBookBookmarkSearchLibraryContext context)
    {
        lock (_gate)
        {
            if (!context.IsValid
                || context.UserSelectionGeneration
                    != StartingContext.UserSelectionGeneration)
            {
                return false;
            }

            return _phase switch
            {
                EBookBookmarkSearchOpenPhase.Validating =>
                    context.MatchesExactly(StartingContext),
                EBookBookmarkSearchOpenPhase.SelectingTarget =>
                    context.MatchesExactly(StartingContext)
                    || IsTargetContext(context),
                EBookBookmarkSearchOpenPhase.TargetSelected =>
                    IsTargetContext(context),
                EBookBookmarkSearchOpenPhase.OpeningReader =>
                    IsTargetContext(context),
                _ => false
            };
        }
    }

    internal void SetHitRevalidated(bool value)
    {
        lock (_gate)
        {
            if (_phase is EBookBookmarkSearchOpenPhase.Validating
                or EBookBookmarkSearchOpenPhase.TargetSelected)
            {
                _hitRevalidated = value;
            }
        }
    }

    internal bool TryPrepareTargetSelection()
    {
        lock (_gate)
        {
            if (_phase != EBookBookmarkSearchOpenPhase.Validating
                || !_hitRevalidated)
            {
                return false;
            }

            _phase = EBookBookmarkSearchOpenPhase.SelectingTarget;
            return true;
        }
    }

    internal bool TryConfirmTargetSelection()
    {
        lock (_gate)
        {
            if (_phase != EBookBookmarkSearchOpenPhase.SelectingTarget)
            {
                return false;
            }

            _phase = EBookBookmarkSearchOpenPhase.TargetSelected;
            return true;
        }
    }

    internal bool TryBeginReaderOpen(out CancellationToken token)
    {
        lock (_gate)
        {
            token = default;
            if (_phase != EBookBookmarkSearchOpenPhase.TargetSelected
                || !_hitRevalidated)
            {
                return false;
            }

            token = _scope.BeginReaderOpen();
            _phase = EBookBookmarkSearchOpenPhase.OpeningReader;
            return true;
        }
    }

    internal bool TryComplete()
    {
        lock (_gate)
        {
            if (_phase != EBookBookmarkSearchOpenPhase.OpeningReader)
            {
                return false;
            }

            _phase = EBookBookmarkSearchOpenPhase.Completed;
            return true;
        }
    }

    internal void Cancel()
    {
        lock (_gate)
        {
            if (_phase is EBookBookmarkSearchOpenPhase.Completed
                or EBookBookmarkSearchOpenPhase.Canceled)
            {
                return;
            }

            _phase = EBookBookmarkSearchOpenPhase.Canceled;
        }

        _scope.CancelSearch();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _phase = EBookBookmarkSearchOpenPhase.Canceled;
            _hitRevalidated = false;
        }

        _scope.Dispose();
    }

    private bool IsTargetContext(
        EBookBookmarkSearchLibraryContext context) =>
        context.IsSingleSelectionFor(Hit.AssetId);
}
