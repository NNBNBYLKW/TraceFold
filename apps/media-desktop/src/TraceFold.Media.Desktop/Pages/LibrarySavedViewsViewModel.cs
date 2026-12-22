using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

public sealed record LibraryFilterIntent(
    long Generation,
    long SelectionGeneration);

public interface ILibraryFilterIntentCoordinator
{
    LibraryFilterIntent BeginIntent();

    bool IsCurrent(
        LibraryFilterIntent intent,
        bool requireSelectionUnchanged = true);

    Task<bool> CommitAsync(
        LibraryQuery query,
        LibraryFilterIntent intent,
        CancellationToken cancellationToken,
        Func<bool>? isAdditionalIntentCurrent = null,
        Action? onCommitted = null,
        bool forceFullBrowse = false);
}

public sealed class LibrarySavedViewItemViewModel(
    SavedViewSummary summary,
    IUiStringProvider strings)
{
    public SavedViewSummary Summary { get; } =
        summary ?? throw new ArgumentNullException(nameof(summary));

    private readonly IUiStringProvider _strings =
        strings ?? throw new ArgumentNullException(nameof(strings));

    public Guid Id => Summary.View.Id;

    public long Version => Summary.View.Version;

    public string Name => Summary.View.Name;

    private string? _trimmedNameForFilter;

    internal string TrimmedNameForFilter =>
        _trimmedNameForFilter ??= Name.Trim();

    public bool CanApply =>
        Summary.DefinitionState == SavedViewDefinitionState.Supported;

    public bool CanUpdate => CanApply;

    public string StateText => _strings.Get(
        Summary.DefinitionState switch
        {
            SavedViewDefinitionState.Supported =>
                UiTextKey.LibrarySavedViewsStateSupported,
            SavedViewDefinitionState.UnknownDefinitionVersion =>
                UiTextKey.LibrarySavedViewsStateUnknownDefinitionVersion,
            SavedViewDefinitionState.InvalidDefinition =>
                UiTextKey.LibrarySavedViewsStateInvalidDefinition,
            SavedViewDefinitionState.MissingOrWrongKindReferences =>
                UiTextKey.LibrarySavedViewsStateMissingReferences,
            _ => UiTextKey.LibrarySavedViewsStateReferenceValidationFailed
        });

    public string IssueCodes => string.Join(
        ", ",
        Summary.Issues.Select(issue =>
            issue.DependencyCode is null
                ? issue.Code
                : $"{issue.Code}: {issue.DependencyCode}"));

    public IReadOnlyList<LibrarySavedViewInvalidReferenceViewModel>
        InvalidReferences { get; } = Array.AsReadOnly(
            summary.Issues
                .Where(issue =>
                    issue.Code
                        == SavedViewIssueCode.MissingOrWrongKindReferences
                    && issue.ReferenceKind is not null
                    && issue.ReferenceId is not null)
                .Select(issue =>
                    new LibrarySavedViewInvalidReferenceViewModel(
                        issue,
                        strings))
                .ToArray());
}

public sealed class LibrarySavedViewInvalidReferenceViewModel(
    SavedViewIssue issue,
    IUiStringProvider strings)
{
    public SavedViewIssue Issue { get; } =
        issue ?? throw new ArgumentNullException(nameof(issue));
    public SavedViewReferenceKind Kind =>
        Issue.ReferenceKind
            ?? throw new InvalidOperationException(
                "saved_view.reference_kind_required");
    public Guid ReferenceId =>
        Issue.ReferenceId
            ?? throw new InvalidOperationException(
                "saved_view.reference_id_required");
    public string DisplayText => string.Format(
        CultureInfo.CurrentCulture,
        strings.Get(Kind switch
        {
            SavedViewReferenceKind.Author =>
                UiTextKey.LibrarySavedViewsInvalidAuthorFormat,
            SavedViewReferenceKind.Series =>
                UiTextKey.LibrarySavedViewsInvalidSeriesFormat,
            SavedViewReferenceKind.Tag =>
                UiTextKey.LibrarySavedViewsInvalidTagFormat,
            _ => throw new ArgumentOutOfRangeException(nameof(issue))
        }),
        ReferenceId.ToString("D"));
    public string AccessibleName => string.Format(
        CultureInfo.CurrentCulture,
        strings.Get(
            UiTextKey.LibrarySavedViewsInvalidReferenceAccessibleFormat),
        DisplayText,
        Issue.DependencyCode ?? Issue.Code);
}

public sealed partial class LibrarySavedViewsViewModel : ObservableObject
{
    private readonly ISavedViewService? _service;
    private readonly IUiWriteGate? _writeGate;
    private readonly IUiStringProvider _strings;
    private readonly Func<CancellationToken, Task> _flushMetadata;
    private readonly Func<LibraryQuery> _readCurrentQuery;
    private readonly Func<LibraryQuery, CancellationToken, Task> _applyQuery;
    private readonly ILibraryFilterIntentCoordinator?
        _filterIntentCoordinator;
    private readonly object _readOperationSync = new();
    private TaskCompletionSource? _activeReadOperation;
    private CancellationTokenSource? _referenceInspectionLifetime;
    private Task? _activeReferenceInspection;
    private bool _loadedSuccessfully;
    private LibrarySavedViewItemViewModel[] _allItems = [];
    private bool _showOnlyInapplicable;
    private string _nameFilterText = string.Empty;
    private string _effectiveNameFilter = string.Empty;
    private long _selectionIntentEpoch;
    private long _draftIntentEpoch;
    private long _referenceIntentEpoch;
    private readonly HashSet<(Guid Id, long Version)>
        _committedReferenceRepairVersions = [];
    private readonly HashSet<(Guid Id, long Version)>
        _committedRenameVersions = [];
    private string? _expectedAutomaticName;
    private SavedViewPublicationState? _publicationState;
    private LibrarySavedViewItemViewModel? _lastValidSelection;
    private readonly Dictionary<Guid, SavedViewNameDraft> _savedViewDrafts = [];
    private string _newViewDraftText = string.Empty;
    private long _newViewDraftRevision;
    private bool _normalizingSelection;

    public LibrarySavedViewsViewModel(
        ISavedViewService? service,
        IUiWriteGate? writeGate,
        IUiStringProvider strings,
        Func<CancellationToken, Task> flushMetadata,
        Func<LibraryQuery> readCurrentQuery,
        Func<LibraryQuery, CancellationToken, Task> applyQuery)
        : this(
            service,
            writeGate,
            strings,
            flushMetadata,
            readCurrentQuery,
            applyQuery,
            filterIntentCoordinator: null)
    {
    }

    internal LibrarySavedViewsViewModel(
        ISavedViewService? service,
        IUiWriteGate? writeGate,
        IUiStringProvider strings,
        Func<CancellationToken, Task> flushMetadata,
        Func<LibraryQuery> readCurrentQuery,
        Func<LibraryQuery, CancellationToken, Task> applyQuery,
        ILibraryFilterIntentCoordinator? filterIntentCoordinator)
    {
        _service = service;
        _writeGate = writeGate;
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _flushMetadata = flushMetadata
            ?? throw new ArgumentNullException(nameof(flushMetadata));
        _readCurrentQuery = readCurrentQuery
            ?? throw new ArgumentNullException(nameof(readCurrentQuery));
        _applyQuery = applyQuery
            ?? throw new ArgumentNullException(nameof(applyQuery));
        _filterIntentCoordinator = filterIntentCoordinator;
        if (!IsAvailable)
        {
            StatusMessage =
                _strings.Get(UiTextKey.LibrarySavedViewsUnavailable);
        }
    }

    public ObservableCollection<LibrarySavedViewItemViewModel> Items { get; } = [];
    public ObservableCollection<LibrarySavedViewInvalidReferenceViewModel>
        SelectedInvalidReferences { get; } = [];

    public bool IsAvailable => _service is not null && _writeGate is not null;

    public string NameLabel =>
        _strings.Get(UiTextKey.LibrarySavedViewsNameLabel);

    public string NamePlaceholder =>
        _strings.Get(UiTextKey.LibrarySavedViewsNamePlaceholder);

    public string NameFilterLabel =>
        _strings.Get(UiTextKey.LibrarySavedViewsNameFilterLabel);

    public string NameFilterPlaceholder =>
        _strings.Get(UiTextKey.LibrarySavedViewsNameFilterPlaceholder);

    public Visibility EmptyVisibility =>
        IsAvailable && _loadedSuccessfully && _allItems.Length == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility InapplicableEmptyVisibility =>
        IsAvailable
        && _loadedSuccessfully
        && _allItems.Length > 0
        && _showOnlyInapplicable
        && InapplicableCount == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility NameFilterEmptyVisibility =>
        IsAvailable
        && _loadedSuccessfully
        && _allItems.Length > 0
        && _effectiveNameFilter.Length > 0
        && Items.Count == 0
        && !(_showOnlyInapplicable && InapplicableCount == 0)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility CountsVisibility =>
        IsAvailable && _loadedSuccessfully
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool ShowOnlyInapplicable => _showOnlyInapplicable;

    public int TotalCount => _loadedSuccessfully ? _allItems.Length : 0;

    public int VisibleCount =>
        _loadedSuccessfully ? Items.Count : 0;

    public string VisibleCountText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.LibrarySavedViewsVisibleCountFormat),
        VisibleCount,
        TotalCount);

    public int InapplicableCount =>
        _loadedSuccessfully
            ? _allItems.Count(item => !item.CanApply)
            : 0;

    public string InapplicableCountText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.LibrarySavedViewsInapplicableCountFormat),
        InapplicableCount,
        TotalCount);

    public bool CanToggleOnlyInapplicable =>
        IsAvailable && !IsBusy && _loadedSuccessfully;

    public bool CanEditNameFilter =>
        IsAvailable && !IsBusy && _loadedSuccessfully;

    public bool CanClearNameFilter =>
        CanEditNameFilter && _nameFilterText.Length > 0;

    public string NameFilterText
    {
        get => _nameFilterText;
        set
        {
            string nextValue = value ?? string.Empty;
            if (StringComparer.Ordinal.Equals(
                    _nameFilterText,
                    nextValue))
            {
                return;
            }

            if (!CanEditNameFilter)
            {
                OnPropertyChanged(nameof(NameFilterText));
                return;
            }

            string nextEffectiveFilter = nextValue.Trim();
            bool visibleSetMayChange =
                !StringComparer.OrdinalIgnoreCase.Equals(
                    _effectiveNameFilter,
                    nextEffectiveFilter);
            _nameFilterText = nextValue;
            _effectiveNameFilter = nextEffectiveFilter;
            if (visibleSetMayChange)
            {
                ApplyLocalFilterProjection();
                OnPropertyChanged(nameof(NameFilterText));
            }
            else
            {
                OnPropertyChanged(nameof(NameFilterText));
                OnPropertyChanged(nameof(CanClearNameFilter));
                ClearNameFilterCommand.NotifyCanExecuteChanged();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearNameFilter))]
    private void ClearNameFilter()
    {
        NameFilterText = string.Empty;
    }

    public void SetOnlyInapplicable(bool value)
    {
        if (!CanToggleOnlyInapplicable
            || _showOnlyInapplicable == value)
        {
            return;
        }

        _showOnlyInapplicable = value;
        ApplyLocalFilterProjection();
    }

    public Visibility LifecycleRestrictionVisibility =>
        IsAvailable && !IsCurrentQueryActive
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string LifecycleRestrictionMessage =>
        _strings.Get(UiTextKey.LibrarySavedViewsActiveOnly);

    private bool IsCurrentQueryActive =>
        _readCurrentQuery().LifecycleState == LibraryLifecycleState.Active;

    [ObservableProperty]
    public partial LibrarySavedViewItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    public partial LibrarySavedViewInvalidReferenceViewModel?
        SelectedInvalidReference
    {
        get;
        set;
    }

    [ObservableProperty]
    public partial string NameText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPreviewVisibility))]
    public partial string SelectedPreviewText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public Visibility SelectedPreviewVisibility =>
        string.IsNullOrEmpty(SelectedPreviewText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility ReferenceRepairVisibility =>
        !IsReferenceRepairSuppressed(SelectedItem)
        && SelectedItem?.Summary.DefinitionState
            == SavedViewDefinitionState
                .MissingOrWrongKindReferences
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string ReferenceRepairHelp =>
        _strings.Get(
            UiTextKey.LibrarySavedViewsReferenceRepairHelp);

    [ObservableProperty]
    public partial bool IsReferenceInspectionLoading { get; private set; }

    public Visibility ReferenceInspectionProgressVisibility =>
        IsReferenceInspectionLoading
            ? Visibility.Visible
            : Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferenceRepairStatusVisibility))]
    public partial string ReferenceRepairStatusMessage
    {
        get;
        private set;
    } = string.Empty;

    public Visibility ReferenceRepairStatusVisibility =>
        string.IsNullOrEmpty(ReferenceRepairStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public bool CanRemoveSelectedReference =>
        CanRemoveSelectedReferenceCore();

    public bool CanRemoveInvalidReferences =>
        CanRemoveInvalidReferencesCore();

    public long ReferenceRepairRevision =>
        Volatile.Read(ref _referenceIntentEpoch);

    public bool IsReferenceRepairTargetCurrent(
        Guid id,
        long version,
        long revision,
        IReadOnlyList<SavedViewReference> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        return SelectedItem is { } item
            && !IsReferenceRepairSuppressed(item)
            && item.Id == id
            && item.Version == version
            && revision == ReferenceRepairRevision
            && SelectedInvalidReferences
                .Select(reference => new SavedViewReference(
                    reference.Kind,
                    reference.ReferenceId))
                .SequenceEqual(references);
    }

    public Task LoadAsync(
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null) =>
        RunReadOperationAsync(
            cancellationToken,
            SelectedItem?.Id,
            isCurrent);

    public void NotifyCurrentQueryChanged()
    {
        OnPropertyChanged(nameof(LifecycleRestrictionVisibility));
        OnPropertyChanged(nameof(LifecycleRestrictionMessage));
        NotifyCommandStates();
    }

    public Task WaitForActiveReadAsync()
    {
        lock (_readOperationSync)
        {
            return _activeReadOperation?.Task ?? Task.CompletedTask;
        }
    }

    public Task WaitForReferenceInspectionAsync()
    {
        lock (_readOperationSync)
        {
            return _activeReferenceInspection ?? Task.CompletedTask;
        }
    }

    public void CancelReferenceInspection()
    {
        CancellationTokenSource? lifetime =
            Interlocked.Exchange(
                ref _referenceInspectionLifetime,
                null);
        lifetime?.Cancel();
        IsReferenceInspectionLoading = false;
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await RunReadOperationAsync(cancellationToken, SelectedItem?.Id);
    }

    private async Task RunReadOperationAsync(
        CancellationToken cancellationToken,
        Guid? selectionId,
        Func<bool>? isCurrent = null)
    {
        SavedViewOwner owner = CaptureOwner(selectionId);
        if (isCurrent?.Invoke() == false)
        {
            return;
        }
        if (!BeginOperation())
        {
            return;
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_readOperationSync)
        {
            _activeReadOperation = completion;
        }

        CancellationToken operationToken = cancellationToken;
        try
        {
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            SavedViewRefreshResult publication =
                await RefreshCoreAsync(
                    cancellationToken,
                    operationToken,
                    selectionId,
                    owner,
                    isCurrent);
            switch (publication.Outcome)
            {
                case SavedViewRefreshOutcome.Published
                    when IsOwnerCurrent(
                        publication.Owner,
                        cancellationToken,
                        operationToken,
                        isCurrent):
                    StatusMessage =
                        _strings.Get(UiTextKey.LibrarySavedViewsLoaded);
                    break;
                case SavedViewRefreshOutcome.PreparationFailed:
                case SavedViewRefreshOutcome.PublicationFailed:
                    PublishReadRefreshFailure(
                        publication,
                        cancellationToken,
                        operationToken,
                        isCurrent);
                    break;
                case SavedViewRefreshOutcome.Skipped:
                    break;
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken,
                isCurrent))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken,
                isCurrent))
            {
                StatusMessage = FailureText(
                    "saved_view.ui_failed");
            }
        }
        finally
        {
            lock (_readOperationSync)
            {
                if (ReferenceEquals(_activeReadOperation, completion))
                {
                    _activeReadOperation = null;
                }
            }

            completion.TrySetResult();
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSaveCurrent))]
    private async Task SaveCurrentAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !BeginOperation())
        {
            return;
        }

        SavedViewOwner owner = CaptureOwner(SelectedItem?.Id);
        string name = NameText;
        bool consumesNewViewDraft =
            owner.SelectedId is null
            && _lastValidSelection is null
            && StringComparer.Ordinal.Equals(
                name,
                _newViewDraftText);
        long newViewDraftRevision =
            Volatile.Read(ref _newViewDraftRevision);
        CancellationToken operationToken = cancellationToken;
        try
        {
            LibraryQuery query = _readCurrentQuery();
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            SavedViewCommandResult result = await _service.CreateAsync(
                name,
                query,
                operationToken);
            if (result.Status == SavedViewCommandStatus.Saved
                && consumesNewViewDraft)
            {
                ConsumeNewViewDraft(
                    name,
                    newViewDraftRevision);
            }
            string? successMessage =
                result.Status == SavedViewCommandStatus.Saved
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.LibrarySavedViewsSavedFormat),
                        result.View!.Name)
                    : null;
            await CompleteWriteAsync(
                result,
                owner,
                result.Status == SavedViewCommandStatus.Saved
                    ? result.View!.Id
                    : null,
                successMessage,
                cancellationToken,
                operationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(
                    "saved_view.ui_failed");
            }
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanApplySelected))]
    private async Task ApplySelectedAsync(CancellationToken cancellationToken)
    {
        LibrarySavedViewItemViewModel? selected = SelectedItem;
        if (_service is null || selected is null || !BeginOperation())
        {
            return;
        }
        Guid selectedId = selected.Id;
        long selectionIntentEpoch = Volatile.Read(
            ref _selectionIntentEpoch);
        SavedViewOwner owner = CaptureOwner(selectedId);
        LibraryFilterIntent? filterIntent = null;
        bool filterCommitPublished = false;
        CancellationToken operationToken = cancellationToken;

        try
        {
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            filterIntent = _filterIntentCoordinator?.BeginIntent();
            await _flushMetadata(lease.CancellationToken);
            if (!IsFilterIntentCurrent(filterIntent)
                || !IsSelectionIntentCurrent(
                    selectedId,
                    selectionIntentEpoch))
            {
                return;
            }
            SavedViewApplyResult result =
                await _service.ResolveForApplyAsync(
                    selected.Id,
                    selected.Version,
                    lease.CancellationToken);
            if (!IsFilterIntentCurrent(filterIntent)
                || !IsSelectionIntentCurrent(
                    selectedId,
                    selectionIntentEpoch))
            {
                return;
            }
            switch (result.Status)
            {
                case SavedViewApplyStatus.Ready
                    when result.Query is { } query:
                    LibraryQuery activeQuery =
                        query.LifecycleState == LibraryLifecycleState.Active
                            ? query
                            : query with
                            {
                                LifecycleState = LibraryLifecycleState.Active
                            };
                    if (_filterIntentCoordinator is null)
                    {
                        await _applyQuery(
                            activeQuery,
                            lease.CancellationToken);
                        filterCommitPublished = true;
                    }
                    else
                    {
                        bool applied =
                            await _filterIntentCoordinator.CommitAsync(
                                activeQuery,
                                filterIntent!,
                                lease.CancellationToken,
                                isAdditionalIntentCurrent: () =>
                                    IsSelectionIntentCurrent(
                                        selectedId,
                                        selectionIntentEpoch),
                                onCommitted: () =>
                                    filterCommitPublished = true,
                                forceFullBrowse: true);
                        filterCommitPublished |= applied;
                        if (!applied)
                        {
                            if (filterCommitPublished
                                && _filterIntentCoordinator.IsCurrent(
                                    filterIntent!,
                                    requireSelectionUnchanged: false)
                                && IsSelectionIntentCurrent(
                                    selectedId,
                                    selectionIntentEpoch))
                            {
                                StatusMessage = _strings.Get(
                                    UiTextKey
                                        .LibraryFilterAppliedRefreshIncomplete);
                            }
                            break;
                        }
                        if (!_filterIntentCoordinator.IsCurrent(
                                filterIntent!,
                                requireSelectionUnchanged: false)
                            || !IsSelectionIntentCurrent(
                                selectedId,
                                selectionIntentEpoch))
                        {
                            break;
                        }
                    }
                    if (!IsFilterIntentCurrent(
                            filterIntent,
                            requirePageSelectionUnchanged: false)
                        || !IsSelectionIntentCurrent(
                            selectedId,
                            selectionIntentEpoch))
                    {
                        break;
                    }
                    StatusMessage = string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey.LibrarySavedViewsAppliedFormat),
                        selected.Name);
                    break;
                case SavedViewApplyStatus.NotFound:
                {
                    SavedViewRefreshResult notFoundRefresh =
                        await RefreshCoreAsync(
                            cancellationToken,
                            operationToken,
                            null,
                            owner,
                            isCurrent: () => IsFilterIntentCurrent(
                                filterIntent,
                                requirePageSelectionUnchanged: true));
                    if (notFoundRefresh.Outcome
                        == SavedViewRefreshOutcome.Published)
                    {
                        if (IsApplyRefreshResultCurrent(
                            notFoundRefresh,
                            filterIntent,
                            cancellationToken,
                            operationToken,
                            requirePageSelectionUnchanged: true))
                        {
                            StatusMessage = _strings.Get(
                                UiTextKey.LibrarySavedViewsNotFound);
                        }
                    }
                    else
                    {
                        PublishApplyRefreshFailure(
                            notFoundRefresh,
                            filterIntent,
                            cancellationToken,
                            operationToken,
                            requirePageSelectionUnchanged: true);
                    }
                    break;
                }
                case SavedViewApplyStatus.VersionConflict:
                {
                    SavedViewRefreshResult conflictRefresh =
                        await RefreshCoreAsync(
                            cancellationToken,
                            operationToken,
                            selected.Id,
                            owner,
                            isCurrent: () => IsFilterIntentCurrent(
                                filterIntent,
                                requirePageSelectionUnchanged: true));
                    if (conflictRefresh.Outcome
                        == SavedViewRefreshOutcome.Published)
                    {
                        if (IsApplyRefreshResultCurrent(
                            conflictRefresh,
                            filterIntent,
                            cancellationToken,
                            operationToken,
                            requirePageSelectionUnchanged: true))
                        {
                            StatusMessage = _strings.Get(
                                UiTextKey.LibrarySavedViewsVersionConflict);
                        }
                    }
                    else
                    {
                        PublishApplyRefreshFailure(
                            conflictRefresh,
                            filterIntent,
                            cancellationToken,
                            operationToken,
                            requirePageSelectionUnchanged: true);
                    }
                    break;
                }
                default:
                    StatusMessage = BlockedText(result.Issues);
                    break;
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsApplyOperationCurrent(
                filterIntent,
                selectedId,
                selectionIntentEpoch,
                requirePageSelectionUnchanged:
                    !filterCommitPublished))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception exception)
        {
            bool stillOwnsResult = IsApplyOperationCurrent(
                filterIntent,
                selectedId,
                selectionIntentEpoch,
                requirePageSelectionUnchanged:
                    !filterCommitPublished);
            if (stillOwnsResult)
            {
                StatusMessage = ApplyFailureText(
                    exception,
                    filterCommitPublished);
            }
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanUpdateSelected))]
    private async Task UpdateSelectedAsync(CancellationToken cancellationToken)
    {
        LibrarySavedViewItemViewModel? selected = SelectedItem;
        if (_service is null || selected is null || !BeginOperation())
        {
            return;
        }

        Guid selectedId = selected.Id;
        long selectedVersion = selected.Version;
        SavedViewOwner owner = CaptureOwner(selectedId);
        CancellationToken operationToken = cancellationToken;
        try
        {
            LibraryQuery query = _readCurrentQuery();
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            SavedViewCommandResult result = await _service.UpdateAsync(
                selectedId,
                selectedVersion,
                query,
                operationToken);
            string? successMessage =
                result.Status == SavedViewCommandStatus.Saved
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.LibrarySavedViewsSavedFormat),
                        result.View!.Name)
                    : null;
            await CompleteWriteAsync(
                result,
                owner,
                selectedId,
                successMessage,
                cancellationToken,
                operationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(
                    "saved_view.ui_failed");
            }
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRenameSelected))]
    private async Task RenameSelectedAsync(CancellationToken cancellationToken)
    {
        LibrarySavedViewItemViewModel? selected = SelectedItem;
        if (_service is null
            || selected is null
            || IsRenameSuppressed(selected)
            || !BeginOperation())
        {
            return;
        }

        Guid selectedId = selected.Id;
        long selectedVersion = selected.Version;
        SavedViewOwner owner = CaptureOwner(selectedId);
        string name = NameText;
        CancellationToken operationToken = cancellationToken;
        try
        {
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            SavedViewCommandResult result = await _service.RenameAsync(
                selectedId,
                selectedVersion,
                name,
                operationToken);
            if (result.Status == SavedViewCommandStatus.Saved)
            {
                SuppressCommittedRename(
                    selectedId,
                    selectedVersion);
            }
            string? successMessage =
                result.Status == SavedViewCommandStatus.Saved
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.LibrarySavedViewsSavedFormat),
                        result.View!.Name)
                    : null;
            await CompleteWriteAsync(
                result,
                owner,
                selectedId,
                successMessage,
                cancellationToken,
                operationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(
                    "saved_view.ui_failed");
            }
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private async Task DeleteSelectedAsync(CancellationToken cancellationToken)
    {
        LibrarySavedViewItemViewModel? selected = SelectedItem;
        if (_service is null || selected is null || !BeginOperation())
        {
            return;
        }

        Guid selectedId = selected.Id;
        long selectedVersion = selected.Version;
        SavedViewOwner owner = CaptureOwner(selectedId);
        string name = selected.Name;
        CancellationToken operationToken = cancellationToken;
        try
        {
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            SavedViewCommandResult result = await _service.DeleteAsync(
                selectedId,
                selectedVersion,
                operationToken);
            string? successMessage =
                result.Status == SavedViewCommandStatus.Saved
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.LibrarySavedViewsDeletedFormat),
                        name)
                    : null;
            await CompleteWriteAsync(
                result,
                owner,
                null,
                successMessage,
                cancellationToken,
                operationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(
                    "saved_view.ui_failed");
            }
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveSelectedReferenceCore))]
    private async Task RemoveSelectedInvalidReferenceAsync(
        CancellationToken cancellationToken)
    {
        LibrarySavedViewItemViewModel? selected = SelectedItem;
        LibrarySavedViewInvalidReferenceViewModel? reference =
            SelectedInvalidReference;
        if (_service is null
            || selected is null
            || reference is null
            || IsReferenceRepairSuppressed(selected)
            || !BeginOperation())
        {
            return;
        }

        Guid selectedId = selected.Id;
        long selectedVersion = selected.Version;
        SavedViewReferenceKind referenceKind = reference.Kind;
        Guid referenceId = reference.ReferenceId;
        long referenceEpoch = Volatile.Read(
            ref _referenceIntentEpoch);
        SavedViewOwner owner = CaptureOwner(selectedId);
        CancellationToken operationToken = cancellationToken;
        try
        {
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            SavedViewCommandResult result =
                await _service.RemoveInvalidReferenceAsync(
                    selectedId,
                    selectedVersion,
                    new SavedViewReference(
                        referenceKind,
                        referenceId),
                    operationToken);
            string? successMessage =
                result.Status == SavedViewCommandStatus.Saved
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey
                                .LibrarySavedViewsReferenceRemovedFormat),
                        reference.DisplayText,
                        result.View!.Name)
                    : null;
            bool canPublish =
                IsOwnerCurrent(
                    owner,
                    cancellationToken,
                    operationToken)
                && referenceEpoch
                    == Volatile.Read(ref _referenceIntentEpoch);
            if (result.Status == SavedViewCommandStatus.Saved)
            {
                SuppressCommittedReferenceRepair(
                    selectedId,
                    selectedVersion);
            }
            if (!canPublish)
            {
                return;
            }
            await CompleteWriteAsync(
                result,
                owner,
                selectedId,
                successMessage,
                cancellationToken,
                operationToken,
                selectedId,
                selectedVersion);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(
                    "saved_view.ui_failed");
            }
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveInvalidReferencesCore))]
    private async Task RemoveInvalidReferencesAsync(
        CancellationToken cancellationToken)
    {
        LibrarySavedViewItemViewModel? selected = SelectedItem;
        LibrarySavedViewInvalidReferenceViewModel[] references =
            SelectedInvalidReferences.ToArray();
        if (_service is null
            || selected is null
            || references.Length == 0
            || IsReferenceRepairSuppressed(selected)
            || !BeginOperation())
        {
            return;
        }

        Guid selectedId = selected.Id;
        long selectedVersion = selected.Version;
        SavedViewReference[] requested = references
            .Select(reference => new SavedViewReference(
                reference.Kind,
                reference.ReferenceId))
            .ToArray();
        long referenceEpoch = Volatile.Read(
            ref _referenceIntentEpoch);
        SavedViewOwner owner = CaptureOwner(selectedId);
        CancellationToken operationToken = cancellationToken;
        try
        {
            await using IMediaOperationLease lease =
                _writeGate!.Begin(cancellationToken);
            operationToken = lease.CancellationToken;
            SavedViewCommandResult result =
                await _service.RemoveInvalidReferencesAsync(
                    selectedId,
                    selectedVersion,
                    requested,
                    operationToken);
            string? successMessage =
                result.Status == SavedViewCommandStatus.Saved
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey
                                .LibrarySavedViewsReferencesRemovedFormat),
                        requested.Length,
                        result.View!.Name)
                    : null;
            bool canPublish =
                IsOwnerCurrent(
                    owner,
                    cancellationToken,
                    operationToken)
                && referenceEpoch
                    == Volatile.Read(ref _referenceIntentEpoch);
            if (result.Status == SavedViewCommandStatus.Saved)
            {
                SuppressCommittedReferenceRepair(
                    selectedId,
                    selectedVersion);
            }
            if (!canPublish)
            {
                return;
            }
            await CompleteWriteAsync(
                result,
                owner,
                selectedId,
                successMessage,
                cancellationToken,
                operationToken,
                selectedId,
                selectedVersion);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(exception.Code);
            }
        }
        catch (Exception)
        {
            if (IsOwnerCurrent(
                owner,
                cancellationToken,
                operationToken))
            {
                StatusMessage = FailureText(
                    "saved_view.ui_failed");
            }
        }
        finally
        {
            EndOperation();
        }
    }

    private LibrarySavedViewItemViewModel[] GetVisibleItems(
        IReadOnlyList<LibrarySavedViewItemViewModel> allItems) =>
        allItems
            .Where(item =>
                (!_showOnlyInapplicable || !item.CanApply)
                && (_effectiveNameFilter.Length == 0
                    || item.TrimmedNameForFilter.Contains(
                        _effectiveNameFilter,
                        StringComparison.OrdinalIgnoreCase)))
            .ToArray();

    private void ApplyLocalFilterProjection()
    {
        LibrarySavedViewItemViewModel? selected = SelectedItem;
        LibrarySavedViewItemViewModel[] visible =
            GetVisibleItems(_allItems);
        LibrarySavedViewItemViewModel? nextSelected =
            selected is not null
            && visible.Any(
                item => ReferenceEquals(item, selected))
                ? selected
                : null;

        SynchronizeVisibleItems(visible);
        if (!ReferenceEquals(SelectedItem, nextSelected))
        {
            SelectedItem = nextSelected;
        }

        NotifyFilterPresentationChanged();
        NotifyCommandStates();
    }

    private void RememberNameDraft(
        LibrarySavedViewItemViewModel item,
        string text)
    {
        if (StringComparer.Ordinal.Equals(text, item.Name))
        {
            _savedViewDrafts.Remove(item.Id);
            return;
        }

        _savedViewDrafts[item.Id] =
            new SavedViewNameDraft(text, item.Name, item.Version);
    }

    private string NameForSelection(LibrarySavedViewItemViewModel item)
    {
        if (_savedViewDrafts.TryGetValue(item.Id, out SavedViewNameDraft draft)
            && draft.Version == item.Version
            && StringComparer.Ordinal.Equals(draft.SavedName, item.Name))
        {
            return draft.Text;
        }

        _savedViewDrafts.Remove(item.Id);
        return item.Name;
    }

    private void RememberNewViewDraft(string text)
    {
        if (StringComparer.Ordinal.Equals(
                _newViewDraftText,
                text))
        {
            return;
        }

        _newViewDraftText = text;
        Interlocked.Increment(ref _newViewDraftRevision);
    }

    private void ConsumeNewViewDraft(
        string submittedName,
        long submittedRevision)
    {
        if (submittedRevision
                != Volatile.Read(ref _newViewDraftRevision)
            || !StringComparer.Ordinal.Equals(
                _newViewDraftText,
                submittedName))
        {
            return;
        }

        _newViewDraftText = string.Empty;
        Interlocked.Increment(ref _newViewDraftRevision);
        if (_lastValidSelection is null
            && SelectedItem is null
            && StringComparer.Ordinal.Equals(
                NameText,
                submittedName))
        {
            _expectedAutomaticName = string.Empty;
            try
            {
                NameText = string.Empty;
            }
            finally
            {
                _expectedAutomaticName = null;
            }
        }
    }

    private bool IsNameTextCompatibleWithTarget(
        LibrarySavedViewItemViewModel? target)
    {
        if (target is null)
        {
            // With no selected row, NameText is the independent "save current
            // filter" draft. Its epoch, not an empty-string convention, owns it.
            return true;
        }

        if (StringComparer.Ordinal.Equals(NameText, target.Name))
        {
            return true;
        }

        return _savedViewDrafts.TryGetValue(
                target.Id,
                out SavedViewNameDraft draft)
            && draft.Version == target.Version
            && StringComparer.Ordinal.Equals(draft.SavedName, target.Name)
            && StringComparer.Ordinal.Equals(NameText, draft.Text);
    }

    private void SynchronizeVisibleItems(
        IReadOnlyList<LibrarySavedViewItemViewModel> desired)
    {
        var desiredSet = new HashSet<LibrarySavedViewItemViewModel>(
            desired,
            ReferenceEqualityComparer.Instance);
        for (int index = Items.Count - 1; index >= 0; index--)
        {
            if (!desiredSet.Contains(Items[index]))
            {
                Items.RemoveAt(index);
            }
        }

        for (int index = 0; index < desired.Count; index++)
        {
            if (index < Items.Count
                && ReferenceEquals(Items[index], desired[index]))
            {
                continue;
            }

            int currentIndex = -1;
            for (int candidate = index; candidate < Items.Count; candidate++)
            {
                if (ReferenceEquals(Items[candidate], desired[index]))
                {
                    currentIndex = candidate;
                    break;
                }
            }

            if (currentIndex >= 0)
            {
                Items.Move(currentIndex, index);
            }
            else
            {
                Items.Insert(index, desired[index]);
            }
        }

        while (Items.Count > desired.Count)
        {
            Items.RemoveAt(Items.Count - 1);
        }
    }

    private void NotifyFilterPresentationChanged()
    {
        OnPropertyChanged(nameof(ShowOnlyInapplicable));
        OnPropertyChanged(nameof(CanToggleOnlyInapplicable));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(VisibleCountText));
        OnPropertyChanged(nameof(InapplicableCount));
        OnPropertyChanged(nameof(InapplicableCountText));
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(InapplicableEmptyVisibility));
        OnPropertyChanged(nameof(NameFilterEmptyVisibility));
        OnPropertyChanged(nameof(CountsVisibility));
        OnPropertyChanged(nameof(CanEditNameFilter));
        OnPropertyChanged(nameof(CanClearNameFilter));
    }

    private async Task<SavedViewRefreshResult> RefreshCoreAsync(
        CancellationToken callerToken,
        CancellationToken operationToken,
        Guid? selectionId,
        SavedViewOwner owner,
        Func<bool>? isCurrent = null)
    {
        if (!IsOwnerCurrent(
            owner,
            callerToken,
            operationToken,
            isCurrent))
        {
            return new(
                owner,
                SavedViewRefreshOutcome.Skipped,
                null);
        }

        IReadOnlyList<SavedViewSummary> summaries;
        try
        {
            summaries = await _service!.ListAsync(operationToken);
        }
        catch (Exception failure)
        {
            return PreparationFailure(
                owner,
                callerToken,
                operationToken,
                isCurrent,
                failure);
        }

        if (!IsOwnerCurrent(
            owner,
            callerToken,
            operationToken,
            isCurrent))
        {
            return new(
                owner,
                SavedViewRefreshOutcome.Skipped,
                null);
        }

        LibrarySavedViewItemViewModel[] nextItems;
        LibrarySavedViewItemViewModel[] visibleItems;
        try
        {
            nextItems = summaries
                .Select(summary =>
                    new LibrarySavedViewItemViewModel(summary, _strings))
                .ToArray();
            visibleItems = GetVisibleItems(nextItems);
        }
        catch (Exception failure)
        {
            return PreparationFailure(
                owner,
                callerToken,
                operationToken,
                isCurrent,
                failure);
        }

        if (!IsOwnerCurrent(
            owner,
            callerToken,
            operationToken,
            isCurrent))
        {
            return new(
                owner,
                SavedViewRefreshOutcome.Skipped,
                null);
        }

        LibrarySavedViewItemViewModel? targetItem =
            selectionId is Guid targetId
                ? visibleItems.FirstOrDefault(item => item.Id == targetId)
                : null;
        var publicationState = new SavedViewPublicationState(
            owner,
            SelectedItem,
            targetItem?.Id,
            targetItem,
            callerToken,
            operationToken,
            isCurrent);
        _publicationState = publicationState;
        try
        {
            if (!IsOwnerCurrent(
                    owner,
                    callerToken,
                    operationToken,
                    isCurrent)
                || !IsPublicationStateCurrent(publicationState))
            {
                return new(
                    owner,
                    SavedViewRefreshOutcome.Skipped,
                    null);
            }

            publicationState.Phase = SavedViewPublicationPhase.Clearing;
            Items.Clear();
            publicationState.Phase =
                SavedViewPublicationPhase.ConfirmingClear;
            if (!ConfirmClearBoundary(publicationState))
            {
                return new(
                    publicationState.LastConfirmedOwner,
                    SavedViewRefreshOutcome.PublicationFailed,
                    null);
            }

            publicationState.Phase =
                SavedViewPublicationPhase.Materializing;
            foreach (LibrarySavedViewItemViewModel item in visibleItems)
            {
                if (!ConfirmPreSelectionBoundary(publicationState))
                {
                    return new(
                        publicationState.LastConfirmedOwner,
                        SavedViewRefreshOutcome.PublicationFailed,
                        null);
                }

                Items.Add(item);
            }
            publicationState.Phase =
                SavedViewPublicationPhase.ConfirmingMaterialization;
            if (!ConfirmPreSelectionBoundary(publicationState))
            {
                return new(
                    publicationState.LastConfirmedOwner,
                    SavedViewRefreshOutcome.PublicationFailed,
                    null);
            }

            _loadedSuccessfully = true;
            publicationState.Phase =
                SavedViewPublicationPhase.SelectingTarget;
            LibrarySavedViewItemViewModel? itemBeforeSelectionWrite =
                SelectedItem;
            SelectedItem = targetItem;
            publicationState.Phase =
                SavedViewPublicationPhase.Notifying;
            if (!ConfirmExplicitSelectionBoundary(
                publicationState,
                itemBeforeSelectionWrite))
            {
                return new(
                    publicationState.LastConfirmedOwner,
                    SavedViewRefreshOutcome.PublicationFailed,
                    null);
            }

            _allItems = nextItems;
            NotifyFilterPresentationChanged();
            NotifyCommandStates();
            if (!ConfirmNotificationBoundary(publicationState))
            {
                return new(
                    publicationState.LastConfirmedOwner,
                    SavedViewRefreshOutcome.PublicationFailed,
                    null);
            }

            _committedReferenceRepairVersions.Clear();
            _committedRenameVersions.Clear();
            return new(
                publicationState.LastConfirmedOwner,
                SavedViewRefreshOutcome.Published,
                null);
        }
        catch (Exception failure)
        {
            return new(
                publicationState.LastConfirmedOwner,
                SavedViewRefreshOutcome.PublicationFailed,
                failure);
        }
        finally
        {
            _publicationState = null;
            _expectedAutomaticName = null;
        }
    }

    private bool ConfirmClearBoundary(
        SavedViewPublicationState state)
    {
        if (!IsPublicationExternallyCurrent(state))
        {
            return false;
        }

        if (state.ClearNullEchoCount == 0)
        {
            return ReferenceEquals(SelectedItem, state.EntryItem)
                && IsOwnerCurrent(
                    state.LastConfirmedOwner,
                    state.CallerToken,
                    state.OperationToken);
        }

        if (state.ClearNullEchoCount != 1
            || state.EntryItem is null
            || SelectedItem is not null)
        {
            return false;
        }

        state.LastConfirmedOwner = CaptureOwner(null);
        return true;
    }

    private bool ConfirmPreSelectionBoundary(
        SavedViewPublicationState state) =>
        IsPublicationExternallyCurrent(state)
        && ReferenceEquals(SelectedItem, state.ObservedItem)
        && IsOwnerCurrent(
            state.LastConfirmedOwner,
            state.CallerToken,
            state.OperationToken);

    private bool ConfirmExplicitSelectionBoundary(
        SavedViewPublicationState state,
        LibrarySavedViewItemViewModel? itemBeforeSelectionWrite)
    {
        LibrarySavedViewItemViewModel? targetItem = state.TargetItem;
        if (!IsPublicationExternallyCurrent(state)
            || !ReferenceEquals(SelectedItem, targetItem))
        {
            return false;
        }

        int expectedEventCount = ReferenceEquals(
            itemBeforeSelectionWrite,
            targetItem)
            ? 0
            : 1;
        if (state.TargetSelectionEventCount != expectedEventCount
            || !IsNameTextCompatibleWithTarget(targetItem))
        {
            return false;
        }

        state.LastConfirmedOwner =
            CaptureOwner(state.TargetId);
        return true;
    }

    private bool ConfirmNotificationBoundary(
        SavedViewPublicationState state)
    {
        LibrarySavedViewItemViewModel? targetItem = state.TargetItem;
        return IsPublicationExternallyCurrent(state)
            && ReferenceEquals(SelectedItem, targetItem)
            && IsNameTextCompatibleWithTarget(targetItem)
            && IsOwnerCurrent(
                state.LastConfirmedOwner,
                state.CallerToken,
                state.OperationToken);
    }

    private bool IsPublicationExternallyCurrent(
        SavedViewPublicationState state)
    {
        if (!IsPublicationStateCurrent(state)
            || state.IsCurrent?.Invoke() == false)
        {
            return false;
        }

        return IsPublicationStateCurrent(state);
    }

    private bool IsPublicationStateCurrent(
        SavedViewPublicationState state) =>
        !state.UnexpectedTransition
        && !state.CallerToken.IsCancellationRequested
        && !state.OperationToken.IsCancellationRequested
        && state.EntryOwner.DraftEpoch
            == Volatile.Read(ref _draftIntentEpoch);

    private bool RecordPublicationSelectionTransition(
        SavedViewPublicationState state,
        LibrarySavedViewItemViewModel? value)
    {
        if (state.UnexpectedTransition
            || state.CallerToken.IsCancellationRequested
            || state.OperationToken.IsCancellationRequested
            || state.EntryOwner.DraftEpoch
                != Volatile.Read(ref _draftIntentEpoch))
        {
            state.UnexpectedTransition = true;
            return false;
        }

        switch (state.Phase)
        {
            case SavedViewPublicationPhase.Clearing
                when state.EntryItem is not null
                    && value is null
                    && state.ClearNullEchoCount == 0
                    && ReferenceEquals(
                        state.ObservedItem,
                        state.EntryItem):
                state.ClearNullEchoCount = 1;
                state.ObservedItem = null;
                return true;
            case SavedViewPublicationPhase.SelectingTarget
                when state.TargetSelectionEventCount == 0
                    && ReferenceEquals(value, state.TargetItem)
                    && (ReferenceEquals(
                            state.ObservedItem,
                            state.EntryItem)
                        || state.ClearNullEchoCount == 1
                            && state.ObservedItem is null):
                state.TargetSelectionEventCount = 1;
                state.ObservedItem = value;
                return true;
            default:
                state.UnexpectedTransition = true;
                return false;
        }
    }

    private SavedViewRefreshResult PreparationFailure(
        SavedViewOwner owner,
        CancellationToken callerToken,
        CancellationToken operationToken,
        Func<bool>? isCurrent,
        Exception failure)
    {
        if (!IsOwnerCurrent(
            owner,
            callerToken,
            operationToken,
            isCurrent))
        {
            return new(
                owner,
                SavedViewRefreshOutcome.Skipped,
                null);
        }

        return new(
            owner,
            SavedViewRefreshOutcome.PreparationFailed,
            failure);
    }

    private async Task<SavedViewWriteCompletion> CompleteWriteAsync(
        SavedViewCommandResult result,
        SavedViewOwner owner,
        Guid? refreshSelectionId,
        string? successMessage,
        CancellationToken callerToken,
        CancellationToken operationToken,
        Guid? committedReferenceRepairId = null,
        long committedReferenceRepairVersion = 0)
    {
        if (!IsOwnerCurrent(owner, callerToken, operationToken))
        {
            return new(
                owner,
                SavedViewRefreshOutcome.Skipped,
                false,
                null);
        }

        if (result.Status != SavedViewCommandStatus.Saved)
        {
            StatusMessage = CommandStatusText(result);
            return new(
                owner,
                SavedViewRefreshOutcome.Skipped,
                true,
                null);
        }

        SavedViewRefreshResult publication = await RefreshCoreAsync(
            callerToken,
            operationToken,
            refreshSelectionId,
            owner);
        bool statusPublished = false;
        if (successMessage is not null
            && IsOwnerCurrent(
                publication.Owner,
                callerToken,
                operationToken))
        {
            bool refreshFailed =
                publication.Outcome
                    is SavedViewRefreshOutcome.PreparationFailed
                        or SavedViewRefreshOutcome.PublicationFailed;
            if (refreshFailed)
            {
                if (committedReferenceRepairId is Guid repairedId)
                {
                    SuppressCommittedReferenceRepair(
                        repairedId,
                        committedReferenceRepairVersion);
                }
            }
            switch (publication.Outcome)
            {
                case SavedViewRefreshOutcome.PreparationFailed:
                case SavedViewRefreshOutcome.Published:
                case SavedViewRefreshOutcome.PublicationFailed:
                    // The original success text means only that the service/CAS
                    // write is durable. A failed reload is stated separately.
                    StatusMessage = refreshFailed
                        ? string.Format(
                            CultureInfo.CurrentCulture,
                            _strings.Get(
                                UiTextKey
                                    .LibrarySavedViewsCommittedRefreshFailedFormat),
                            successMessage)
                        : successMessage;
                    statusPublished = true;
                    break;
            }
        }

        return new(
            publication.Owner,
            publication.Outcome,
            statusPublished,
            publication.Failure);
    }

    private string CommandStatusText(SavedViewCommandResult result) =>
        result.Status switch
        {
            SavedViewCommandStatus.NotFound =>
                _strings.Get(UiTextKey.LibrarySavedViewsNotFound),
            SavedViewCommandStatus.VersionConflict =>
                _strings.Get(UiTextKey.LibrarySavedViewsVersionConflict),
            _ => BlockedText(result.Issues)
        };

    private string BlockedText(IReadOnlyList<SavedViewIssue> issues)
    {
        string message =
            _strings.Get(UiTextKey.LibrarySavedViewsBlocked);
        string issuesText = string.Join(
            ", ",
            issues.Select(issue =>
                issue.DependencyCode is null
                    ? issue.Code
                    : $"{issue.Code}: {issue.DependencyCode}"));
        return issuesText.Length == 0
            ? message
            : $"{message} {issuesText}";
    }

    private string FailureText(string code) => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.LibrarySavedViewsFailedFormat),
        code);

    private bool IsFilterIntentCurrent(
        LibraryFilterIntent? intent,
        bool requirePageSelectionUnchanged = true) =>
        _filterIntentCoordinator is null
        || intent is not null
            && _filterIntentCoordinator.IsCurrent(
                intent,
                requirePageSelectionUnchanged);

    private bool IsApplyOperationCurrent(
        LibraryFilterIntent? filterIntent,
        Guid selectedId,
        long selectionIntentEpoch,
        bool requirePageSelectionUnchanged) =>
        IsFilterIntentCurrent(
            filterIntent,
            requirePageSelectionUnchanged)
        && IsSelectionIntentCurrent(
            selectedId,
            selectionIntentEpoch);

    private void PublishReadRefreshFailure(
        SavedViewRefreshResult publication,
        CancellationToken callerToken,
        CancellationToken operationToken,
        Func<bool>? isCurrent)
    {
        Exception? failure = publication.Failure;
        if (failure is null
            || publication.Outcome
                is not SavedViewRefreshOutcome.PreparationFailed
                    and not SavedViewRefreshOutcome.PublicationFailed
            || !IsOwnerCurrent(
                publication.Owner,
                callerToken,
                operationToken,
                isCurrent))
        {
            return;
        }

        StatusMessage = failure
            is SavedViewServiceException serviceException
            ? FailureText(serviceException.Code)
            : FailureText("saved_view.ui_failed");
    }

    private bool IsApplyRefreshResultCurrent(
        SavedViewRefreshResult publication,
        LibraryFilterIntent? filterIntent,
        CancellationToken callerToken,
        CancellationToken operationToken,
        bool requirePageSelectionUnchanged) =>
        publication.Outcome != SavedViewRefreshOutcome.Skipped
        && IsFilterIntentCurrent(
            filterIntent,
            requirePageSelectionUnchanged)
        && IsOwnerCurrent(
            publication.Owner,
            callerToken,
            operationToken);

    private void PublishApplyRefreshFailure(
        SavedViewRefreshResult publication,
        LibraryFilterIntent? filterIntent,
        CancellationToken callerToken,
        CancellationToken operationToken,
        bool requirePageSelectionUnchanged)
    {
        Exception? failure = publication.Failure;
        if (failure is null
            || publication.Outcome
                is not SavedViewRefreshOutcome.PreparationFailed
                    and not SavedViewRefreshOutcome.PublicationFailed
            || !IsApplyRefreshResultCurrent(
                publication,
                filterIntent,
                callerToken,
                operationToken,
                requirePageSelectionUnchanged))
        {
            return;
        }

        StatusMessage = failure switch
        {
            SavedViewServiceException serviceException =>
                FailureText(serviceException.Code),
            _ => FailureText("saved_view.ui_failed")
        };
    }

    private bool IsSelectionIntentCurrent(
        Guid selectedId,
        long selectionIntentEpoch) =>
        selectionIntentEpoch
            == Volatile.Read(ref _selectionIntentEpoch)
        && SelectedItem?.Id == selectedId;

    private string ApplyFailureText(
        Exception exception,
        bool filterCommitPublished)
    {
        if (filterCommitPublished)
        {
            return _strings.Get(
                exception is OperationCanceledException
                    ? UiTextKey
                        .LibraryFilterAppliedRefreshIncomplete
                    : UiTextKey.LibraryFilterAppliedRefreshFailed);
        }

        return exception switch
        {
            MetadataFlushFailedException =>
                _strings.Get(UiTextKey.MetadataEditorSaveFailed),
            MediaOperationRejectedException or
                OperationCanceledException =>
                _strings.Get(UiTextKey.SearchNavigationShuttingDown),
            _ => FailureText("saved_view.ui_failed")
        };
    }

    private SavedViewOwner CaptureOwner(Guid? selectedId) =>
        new(
            selectedId,
            Volatile.Read(ref _selectionIntentEpoch),
            Volatile.Read(ref _draftIntentEpoch));

    private bool IsOwnerCurrent(
        SavedViewOwner owner,
        CancellationToken callerToken,
        CancellationToken operationToken,
        Func<bool>? isCurrent = null) =>
        !callerToken.IsCancellationRequested
        && !operationToken.IsCancellationRequested
        && owner.SelectionEpoch
            == Volatile.Read(ref _selectionIntentEpoch)
        && owner.DraftEpoch
            == Volatile.Read(ref _draftIntentEpoch)
        && SelectedItem?.Id == owner.SelectedId
        && isCurrent?.Invoke() != false;

    private bool BeginOperation()
    {
        if (!IsAvailable || IsBusy)
        {
            return false;
        }

        IsBusy = true;
        return true;
    }

    private void EndOperation()
    {
        IsBusy = false;
        NotifyCommandStates();
    }

    private bool CanRefresh() => IsAvailable && !IsBusy;

    private bool CanSaveCurrent() =>
        IsAvailable
        && !IsBusy
        && IsCurrentQueryActive
        && !string.IsNullOrWhiteSpace(NameText);

    private bool CanApplySelected() =>
        IsAvailable && !IsBusy && SelectedItem?.CanApply == true;

    private bool CanUpdateSelected() =>
        IsAvailable
        && !IsBusy
        && IsCurrentQueryActive
        && SelectedItem?.CanUpdate == true;

    private bool CanRenameSelected() =>
        IsAvailable
        && !IsBusy
        && SelectedItem is not null
        && !IsRenameSuppressed(SelectedItem)
        && !string.IsNullOrWhiteSpace(NameText);

    private bool CanDeleteSelected() =>
        IsAvailable && !IsBusy && SelectedItem is not null;

    private bool CanRemoveSelectedReferenceCore() =>
        IsAvailable
        && !IsBusy
        && !IsReferenceRepairSuppressed(SelectedItem)
        && SelectedItem?.Summary.DefinitionState
            == SavedViewDefinitionState
                .MissingOrWrongKindReferences
        && SelectedInvalidReference is not null;

    private bool CanRemoveInvalidReferencesCore() =>
        IsAvailable
        && !IsBusy
        && !IsReferenceRepairSuppressed(SelectedItem)
        && SelectedItem?.Summary.DefinitionState
            == SavedViewDefinitionState
                .MissingOrWrongKindReferences
        && SelectedInvalidReferences.Count > 0;

    partial void OnNameTextChanged(string value)
    {
        string? expectedName = _expectedAutomaticName;
        _expectedAutomaticName = null;
        if (expectedName is null
            || !StringComparer.Ordinal.Equals(expectedName, value))
        {
            Interlocked.Increment(ref _draftIntentEpoch);
        }
        if (_lastValidSelection is { } selected)
        {
            RememberNameDraft(selected, value);
        }
        else
        {
            RememberNewViewDraft(value);
        }
        SaveCurrentCommand.NotifyCanExecuteChanged();
        RenameSelectedCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedItemChanged(LibrarySavedViewItemViewModel? value)
    {
        if (value is not null
            && !Items.Any(item => ReferenceEquals(item, value)))
        {
            if (!_normalizingSelection)
            {
                _normalizingSelection = true;
                try
                {
                    SelectedItem =
                        _lastValidSelection is { } previous
                        && Items.Any(item => ReferenceEquals(item, previous))
                            ? previous
                            : null;
                }
                finally
                {
                    _normalizingSelection = false;
                }
            }
            return;
        }
        if (_normalizingSelection)
        {
            _lastValidSelection = value;
            return;
        }

        if (!ReferenceEquals(_lastValidSelection, value))
        {
            if (_lastValidSelection is { } previous)
            {
                RememberNameDraft(previous, NameText);
            }
            _lastValidSelection = value;
        }

        long selectionEpoch = Interlocked.Increment(
            ref _selectionIntentEpoch);
        Interlocked.Increment(ref _referenceIntentEpoch);
        CancellationTokenSource? priorInspection =
            Interlocked.Exchange(
                ref _referenceInspectionLifetime,
                null);
        priorInspection?.Cancel();
        SelectedInvalidReference = null;
        SelectedInvalidReferences.Clear();
        IsReferenceInspectionLoading = false;
        ReferenceRepairStatusMessage = string.Empty;
        bool expectedAutomaticName =
            _publicationState is { } publicationState
            && RecordPublicationSelectionTransition(
                publicationState,
                value);
        string name = value is null
            ? _newViewDraftText
            : NameForSelection(value);
        if (expectedAutomaticName)
        {
            _expectedAutomaticName = name;
            try
            {
                NameText = name;
            }
            finally
            {
                if (_expectedAutomaticName is { } pendingName
                    && StringComparer.Ordinal.Equals(
                        pendingName,
                        name))
                {
                    _expectedAutomaticName = null;
                }
            }
        }
        else
        {
            NameText = name;
        }
        UpdateSelectedPreview(value);
        OnPropertyChanged(nameof(ReferenceRepairVisibility));
        OnPropertyChanged(nameof(CanRemoveSelectedReference));
        OnPropertyChanged(nameof(CanRemoveInvalidReferences));
        NotifyCommandStates();
        if (value?.Summary.DefinitionState
                == SavedViewDefinitionState
                    .MissingOrWrongKindReferences
            && !IsReferenceRepairSuppressed(value))
        {
            StartReferenceInspection(value, selectionEpoch);
        }
    }

    partial void OnSelectedInvalidReferenceChanged(
        LibrarySavedViewInvalidReferenceViewModel? value)
    {
        _ = value;
        Interlocked.Increment(ref _referenceIntentEpoch);
        OnPropertyChanged(nameof(CanRemoveSelectedReference));
        OnPropertyChanged(nameof(CanRemoveInvalidReferences));
        RemoveSelectedInvalidReferenceCommand
            .NotifyCanExecuteChanged();
        RemoveInvalidReferencesCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsReferenceInspectionLoadingChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(
            nameof(ReferenceInspectionProgressVisibility));
    }

    private void UpdateSelectedPreview(LibrarySavedViewItemViewModel? item)
    {
        SelectedPreviewText = string.Empty;
        if (item is null)
        {
            return;
        }

        try
        {
            SavedViewDefinitionResult definition =
                SavedViewDefinitionCodec.Decode(
                    item.Summary.View.DefinitionVersion,
                    item.Summary.View.DefinitionJson);
            if (definition.Query is { } query)
            {
                SelectedPreviewText = BuildSelectedPreviewText(
                    _strings,
                    query);
            }
        }
        catch
        {
            // Existing row state remains authoritative; do not infer a query.
        }
    }

    private bool IsReferenceRepairSuppressed(
        LibrarySavedViewItemViewModel? item) =>
        item is not null
        && _committedReferenceRepairVersions.Contains(
            (item.Id, item.Version));

    private bool IsRenameSuppressed(
        LibrarySavedViewItemViewModel? item) =>
        item is not null
        && _committedRenameVersions.Contains(
            (item.Id, item.Version));

    private void SuppressCommittedRename(
        Guid id,
        long version)
    {
        if (!_committedRenameVersions.Add((id, version)))
        {
            return;
        }

        if (SelectedItem is { } selected
            && selected.Id == id
            && selected.Version == version)
        {
            RenameSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    private void SuppressCommittedReferenceRepair(
        Guid id,
        long version)
    {
        if (!_committedReferenceRepairVersions.Add((id, version)))
        {
            return;
        }
        if (SelectedItem is not { } selected
            || selected.Id != id
            || selected.Version != version)
        {
            return;
        }

        CancellationTokenSource? lifetime =
            Interlocked.Exchange(
                ref _referenceInspectionLifetime,
                null);
        lifetime?.Cancel();
        IsReferenceInspectionLoading = false;
        SelectedInvalidReference = null;
        SelectedInvalidReferences.Clear();
        ReferenceRepairStatusMessage = string.Empty;
        Interlocked.Increment(ref _referenceIntentEpoch);
        OnPropertyChanged(nameof(ReferenceRepairVisibility));
        OnPropertyChanged(nameof(CanRemoveSelectedReference));
        OnPropertyChanged(nameof(CanRemoveInvalidReferences));
        RemoveSelectedInvalidReferenceCommand
            .NotifyCanExecuteChanged();
        RemoveInvalidReferencesCommand.NotifyCanExecuteChanged();
    }

    private void StartReferenceInspection(
        LibrarySavedViewItemViewModel item,
        long selectionEpoch)
    {
        if (_service is null)
        {
            ReferenceRepairStatusMessage =
                _strings.Get(UiTextKey.LibrarySavedViewsUnavailable);
            return;
        }

        var lifetime = new CancellationTokenSource();
        _referenceInspectionLifetime = lifetime;
        IsReferenceInspectionLoading = true;
        ReferenceRepairStatusMessage = _strings.Get(
            UiTextKey.LibrarySavedViewsReferenceInspectionLoading);
        Task inspection = InspectReferencesAsync(
            item,
            selectionEpoch,
            lifetime);
        lock (_readOperationSync)
        {
            _activeReferenceInspection = inspection;
        }
    }

    private async Task InspectReferencesAsync(
        LibrarySavedViewItemViewModel item,
        long selectionEpoch,
        CancellationTokenSource lifetime)
    {
        bool IsCurrent() =>
            selectionEpoch
                == Volatile.Read(ref _selectionIntentEpoch)
            && ReferenceEquals(SelectedItem, item)
            && ReferenceEquals(
                _referenceInspectionLifetime,
                lifetime);
        try
        {
            SavedViewReferenceInspectionResult result =
                await _service!.InspectInvalidReferencesAsync(
                    item.Id,
                    item.Version,
                    lifetime.Token);
            if (!IsCurrent())
            {
                return;
            }
            IsReferenceInspectionLoading = false;
            if (result.Status
                != SavedViewReferenceInspectionStatus.Ready)
            {
                ReferenceRepairStatusMessage = result.Issues.Count == 0
                    ? FailureText(
                        SavedViewIssueCode.ReferenceValidationFailed)
                    : FailureText(result.Issues[0].Code);
                return;
            }

            SelectedInvalidReferences.Clear();
            Interlocked.Increment(ref _referenceIntentEpoch);
            foreach (SavedViewIssue issue in result.Issues)
            {
                if (issue.Code
                        == SavedViewIssueCode
                            .MissingOrWrongKindReferences
                    && issue.ReferenceKind is not null
                    && issue.ReferenceId is not null)
                {
                    SelectedInvalidReferences.Add(
                        new LibrarySavedViewInvalidReferenceViewModel(
                            issue,
                            _strings));
                }
            }
            ReferenceRepairStatusMessage =
                SelectedInvalidReferences.Count == 0
                    ? _strings.Get(
                        UiTextKey
                            .LibrarySavedViewsReferenceNoLongerInvalid)
                    : string.Empty;
            OnPropertyChanged(nameof(CanRemoveSelectedReference));
            OnPropertyChanged(nameof(CanRemoveInvalidReferences));
            RemoveSelectedInvalidReferenceCommand
                .NotifyCanExecuteChanged();
            RemoveInvalidReferencesCommand.NotifyCanExecuteChanged();
        }
        catch (OperationCanceledException)
            when (lifetime.IsCancellationRequested)
        {
        }
        catch (SavedViewServiceException exception)
        {
            if (IsCurrent())
            {
                IsReferenceInspectionLoading = false;
                ReferenceRepairStatusMessage =
                    FailureText(exception.Code);
            }
        }
        catch
        {
            if (IsCurrent())
            {
                IsReferenceInspectionLoading = false;
                ReferenceRepairStatusMessage = FailureText(
                    SavedViewIssueCode.ReferenceValidationFailed);
            }
        }
        finally
        {
            if (ReferenceEquals(
                _referenceInspectionLifetime,
                lifetime))
            {
                _referenceInspectionLifetime = null;
            }
            lifetime.Dispose();
        }
    }

    internal static string BuildSelectedPreviewText(
        IUiStringProvider strings,
        LibraryQuery query)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(query);
        var lines = new List<string>
        {
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.LibraryFilterLifecycleFormat),
                strings.Get(query.LifecycleState switch
                {
                    LibraryLifecycleState.Active =>
                        UiTextKey.LibraryLifecycleActive,
                    LibraryLifecycleState.Archived =>
                        UiTextKey.LibraryLifecycleArchived,
                    LibraryLifecycleState.Removed =>
                        UiTextKey.LibraryLifecycleRemoved,
                    _ => UiTextKey.LibraryLifecycleUnknown
                }))
        };
        bool hasRestriction =
            query.LifecycleState != LibraryLifecycleState.Active;
        if (!string.IsNullOrEmpty(query.SearchText))
        {
            hasRestriction = true;
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.LibrarySavedViewsPreviewSearchFormat),
                query.SearchText));
            if (query.SearchScope == LibrarySearchScope.NamesAndMusicTags)
            {
                hasRestriction = true;
                lines.Add(strings.Get(
                    UiTextKey.LibraryFilterSearchScopeMusicTags));
            }
        }
        if (query.Media != LibraryMediaFilter.All)
        {
            hasRestriction = true;
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.LibraryFilterMediaFormat),
                strings.Get(query.Media switch
                {
                    LibraryMediaFilter.Image => UiTextKey.LibraryMediaKindImage,
                    LibraryMediaFilter.Video => UiTextKey.LibraryMediaKindVideo,
                    LibraryMediaFilter.Comic => UiTextKey.LibraryMediaKindComic,
                    LibraryMediaFilter.Audio => UiTextKey.LibraryMediaKindAudio,
                    LibraryMediaFilter.Software =>
                        UiTextKey.LibraryMediaKindSoftware,
                    LibraryMediaFilter.EBook =>
                        UiTextKey.LibraryMediaKindEBook,
                    _ => UiTextKey.LibraryMediaKindUnknown
                })));
        }
        if (query.ReadingProgress.IsResumeFilter())
        {
            hasRestriction = true;
            lines.Add(strings.Get(
                query.ReadingProgress
                    == LibraryReadingProgressFilter.InProgress
                    ? UiTextKey.LibraryFilterReadingProgressInProgress
                    : UiTextKey.LibraryFilterReadingProgressHasSavedPosition));
        }
        if (query.FavoriteFilter == LibraryFavoriteFilter.OnlyFavorites)
        {
            hasRestriction = true;
            lines.Add(strings.Get(UiTextKey.LibraryFilterFavoritesOnly));
        }
        if (query.AuthorIds.Count > 0)
        {
            hasRestriction = true;
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey.LibrarySavedViewsPreviewAuthorCountFormat),
                query.AuthorIds.Count));
        }
        if (query.SeriesId.HasValue)
        {
            hasRestriction = true;
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.LibraryFilterSeriesFormat),
                strings.Get(
                    UiTextKey.LibrarySavedViewsPreviewSeriesSpecified)));
        }
        if (query.TagIds.Count > 0)
        {
            hasRestriction = true;
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey.LibrarySavedViewsPreviewTagCountFormat),
                query.TagIds.Count));
        }
        if (query.MissingAuthors)
        {
            hasRestriction = true;
            lines.Add(strings.Get(UiTextKey.LibraryFilterMissingAuthors));
        }
        if (query.MissingSeries)
        {
            hasRestriction = true;
            lines.Add(strings.Get(UiTextKey.LibraryFilterMissingSeries));
        }
        if (query.MissingTags)
        {
            hasRestriction = true;
            lines.Add(strings.Get(UiTextKey.LibraryFilterMissingTags));
        }
        if (query.DisplayName != LibraryDisplayNameFilter.All)
        {
            hasRestriction = true;
            lines.Add(strings.Get(
                query.DisplayName == LibraryDisplayNameFilter.Customized
                    ? UiTextKey.LibraryFilterDisplayNameCustomized
                    : UiTextKey.LibraryFilterDisplayNameActual));
        }
        if (!hasRestriction)
        {
            lines.Add(strings.Get(
                UiTextKey.LibrarySavedViewsPreviewNoAdditionalFilters));
        }
        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.LibrarySavedViewsPreviewSortFormat),
            strings.Get(query.SortField switch
            {
                LibrarySortField.CreatedAt =>
                    UiTextKey.LibrarySavedViewsSortCreatedAt,
                LibrarySortField.DisplayName =>
                    UiTextKey.LibrarySavedViewsSortDisplayName,
                LibrarySortField.ActualFilename =>
                    UiTextKey.LibrarySavedViewsSortActualFilename,
                LibrarySortField.MediaKind =>
                    UiTextKey.LibrarySavedViewsSortMediaKind,
                _ => UiTextKey.LibrarySavedViewsSortCreatedAt
            }),
            strings.Get(query.SortDirection switch
            {
                LibrarySortDirection.Ascending =>
                    UiTextKey.LibrarySavedViewsSortAscending,
                LibrarySortDirection.Descending =>
                    UiTextKey.LibrarySavedViewsSortDescending,
                _ => UiTextKey.LibrarySavedViewsSortAscending
            })));
        return string.Join(Environment.NewLine, lines);
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        NotifyCommandStates();
    }

    private void NotifyCommandStates()
    {
        OnPropertyChanged(nameof(CanToggleOnlyInapplicable));
        OnPropertyChanged(nameof(CanEditNameFilter));
        OnPropertyChanged(nameof(CanClearNameFilter));
        ClearNameFilterCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        SaveCurrentCommand.NotifyCanExecuteChanged();
        ApplySelectedCommand.NotifyCanExecuteChanged();
        UpdateSelectedCommand.NotifyCanExecuteChanged();
        RenameSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedInvalidReferenceCommand
            .NotifyCanExecuteChanged();
        RemoveInvalidReferencesCommand.NotifyCanExecuteChanged();
    }

    private readonly record struct SavedViewOwner(
        Guid? SelectedId,
        long SelectionEpoch,
        long DraftEpoch);

    private readonly record struct SavedViewNameDraft(
        string Text,
        string SavedName,
        long Version);

    private enum SavedViewRefreshOutcome
    {
        Skipped,
        PreparationFailed,
        Published,
        PublicationFailed
    }

    private enum SavedViewPublicationPhase
    {
        Prepared,
        Clearing,
        ConfirmingClear,
        Materializing,
        ConfirmingMaterialization,
        SelectingTarget,
        Notifying
    }

    private sealed class SavedViewPublicationState(
        SavedViewOwner entryOwner,
        LibrarySavedViewItemViewModel? entryItem,
        Guid? targetId,
        LibrarySavedViewItemViewModel? targetItem,
        CancellationToken callerToken,
        CancellationToken operationToken,
        Func<bool>? isCurrent)
    {
        public SavedViewOwner EntryOwner { get; } = entryOwner;

        public LibrarySavedViewItemViewModel? EntryItem { get; } = entryItem;

        public Guid? TargetId { get; } = targetId;

        public LibrarySavedViewItemViewModel? TargetItem { get; } = targetItem;

        public CancellationToken CallerToken { get; } = callerToken;

        public CancellationToken OperationToken { get; } = operationToken;

        public Func<bool>? IsCurrent { get; } = isCurrent;

        public SavedViewOwner LastConfirmedOwner { get; set; } = entryOwner;

        public LibrarySavedViewItemViewModel? ObservedItem { get; set; } =
            entryItem;

        public SavedViewPublicationPhase Phase { get; set; }

        public int ClearNullEchoCount { get; set; }

        public int TargetSelectionEventCount { get; set; }

        public bool UnexpectedTransition { get; set; }
    }

    private readonly record struct SavedViewRefreshResult(
        SavedViewOwner Owner,
        SavedViewRefreshOutcome Outcome,
        Exception? Failure);

    private readonly record struct SavedViewWriteCompletion(
        SavedViewOwner Owner,
        SavedViewRefreshOutcome Outcome,
        bool StatusPublished,
        Exception? Failure);
}
