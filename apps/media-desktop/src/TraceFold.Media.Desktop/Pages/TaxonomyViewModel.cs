using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Desktop.Pages;

public sealed record TaxonomyKindOption(
    TaxonomyKind Kind,
    string DisplayName);

public sealed class TaxonomyViewModel : ObservableObject
{
    private readonly ITaxonomyManagementQueryService _query;
    private readonly ITaxonomyService _taxonomy;
    private readonly ITaxonomyMaintenanceService _maintenance;
    private readonly ITaxonomyMaintenanceDialogService _dialogs;
    private readonly IUiStringProvider _strings;
    private readonly ILogger<TaxonomyViewModel>? _logger;
    private readonly IUiWriteGate? _uiWrites;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private long _reloadGeneration;
    private int _pendingWriteCount;
    private TaxonomyKind _selectedKind = TaxonomyKind.Author;
    private string _searchText = string.Empty;
    private TaxonomyReferenceFilter _referenceFilter =
        TaxonomyReferenceFilter.All;
    private TaxonomySortField _sortField = TaxonomySortField.DisplayName;
    private TaxonomySortDirection _sortDirection =
        TaxonomySortDirection.Ascending;
    private string _statusMessage = string.Empty;
    private bool _isBusy;
    private bool _isWriteBusy;
    private bool _settingQuery;
    private TaxonomyManagementTermDto? _renameConflictTarget;
    private bool _canUndoMaintenance;
    private string _undoBannerMessage = string.Empty;

    public TaxonomyViewModel(
        ITaxonomyManagementQueryService query,
        ITaxonomyService taxonomy,
        ITaxonomyMaintenanceService maintenance,
        ITaxonomyMaintenanceDialogService dialogs,
        IUiStringProvider strings,
        ILogger<TaxonomyViewModel>? logger = null,
        IUiWriteGate? uiWrites = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(maintenance);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(strings);
        _query = query;
        _taxonomy = taxonomy;
        _maintenance = maintenance;
        _dialogs = dialogs;
        _strings = strings;
        _logger = logger;
        _uiWrites = uiWrites;
        KindOptions =
        [
            new(
                TaxonomyKind.Author,
                _strings.Get(UiTextKey.TaxonomyKindAuthor)),
            new(
                TaxonomyKind.Series,
                _strings.Get(UiTextKey.TaxonomyKindSeries)),
            new(
                TaxonomyKind.Tag,
                _strings.Get(UiTextKey.TaxonomyKindTag))
        ];
        Selection = new TaxonomySelectionViewModel();
        Selection.PropertyChanged += OnSelectionPropertyChanged;
        CreateCommand = new AsyncRelayCommand<string?>(
            CreateAsync,
            _ => CanCreate);
        RenameCommand = new AsyncRelayCommand<string?>(
            RenameAsync,
            _ => CanRename);
        MergeCommand = new AsyncRelayCommand(
            MergeAsync,
            () => CanMerge);
        DeleteSelectionCommand = new AsyncRelayCommand(
            DeleteSelectionAsync,
            () => CanDeleteSelection);
        UndoCommand = new AsyncRelayCommand(
            UndoMaintenanceAsync,
            () => CanExecuteUndo);
        _maintenance.UndoStateChanged += OnUndoStateChanged;
        UpdateUndoState();
    }

    public IReadOnlyList<TaxonomyKindOption> KindOptions { get; }

    public ObservableCollection<TaxonomyManagementTermDto> Terms { get; } = [];

    public event EventHandler? TermsReplacing;

    public event EventHandler? TermsReplaced;

    public TaxonomySelectionViewModel Selection { get; }

    public IAsyncRelayCommand<string?> CreateCommand { get; }

    public IAsyncRelayCommand<string?> RenameCommand { get; }

    public IAsyncRelayCommand MergeCommand { get; }

    public IAsyncRelayCommand DeleteSelectionCommand { get; }

    public IAsyncRelayCommand DeleteCommand => DeleteSelectionCommand;

    public IAsyncRelayCommand UndoCommand { get; }

    public TaxonomyKind SelectedKind
    {
        get => _selectedKind;
        set
        {
            if (SetProperty(ref _selectedKind, value))
            {
                OnPropertyChanged(nameof(SelectedKindDisplayName));
                if (!_settingQuery)
                {
                    ClearSelectionForQueryChange();
                    QueueReload(preserveSelection: false);
                }
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            value ??= string.Empty;
            if (SetProperty(ref _searchText, value))
            {
                if (!_settingQuery)
                {
                    ClearSelectionForQueryChange();
                    QueueReload(preserveSelection: false);
                }
            }
        }
    }

    public TaxonomyReferenceFilter ReferenceFilter
    {
        get => _referenceFilter;
        set
        {
            if (SetProperty(ref _referenceFilter, value))
            {
                if (!_settingQuery)
                {
                    ClearSelectionForQueryChange();
                    QueueReload(preserveSelection: false);
                }
            }
        }
    }

    public TaxonomySortField SortField
    {
        get => _sortField;
        set
        {
            if (SetProperty(ref _sortField, value))
            {
                QueueReload(preserveSelection: true);
            }
        }
    }

    public TaxonomySortDirection SortDirection
    {
        get => _sortDirection;
        set
        {
            if (SetProperty(ref _sortDirection, value))
            {
                QueueReload(preserveSelection: true);
            }
        }
    }

    // The inspector uses this projection while the page synchronizes the
    // Extended ListView through Selection.
    public TaxonomyManagementTermDto? SelectedTerm
    {
        get => Selection.SingleSelectedTerm;
        set => ReplaceSelection(value is null ? [] : [value]);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyWriteCommandState();
            }
        }
    }

    public bool IsWriteBusy
    {
        get => _isWriteBusy;
        private set
        {
            if (SetProperty(ref _isWriteBusy, value))
            {
                NotifyWriteCommandState();
            }
        }
    }

    public IReadOnlyList<TaxonomyManagementTermDto> DeleteBlockers =>
        Selection.DeleteBlockers;

    public int SelectedCount => Selection.SelectedCount;

    public int SelectedReferenceCount =>
        Selection.Capture().Sum(term => term.ReferenceCount);

    public int SelectedInboxReferenceCount =>
        Selection.Capture().Sum(term => term.InboxReferenceCount);

    public int SelectedLibraryReferenceCount =>
        Selection.Capture().Sum(term => term.LibraryReferenceCount);

    public string SelectedDisplayName => SelectedTerm?.DisplayName ?? string.Empty;

    public string SelectedKindDisplayName => KindOptions
        .Single(option => option.Kind == SelectedKind)
        .DisplayName;

    public int SelectedTermInboxReferenceCount =>
        SelectedTerm?.InboxReferenceCount ?? 0;

    public int SelectedTermLibraryReferenceCount =>
        SelectedTerm?.LibraryReferenceCount ?? 0;

    public int SelectedTermReferenceCount => SelectedTerm?.ReferenceCount ?? 0;

    public Visibility EmptyInspectorVisibility =>
        Selection.SelectedCount == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SingleInspectorVisibility =>
        Selection.IsSingleSelection
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility MultipleInspectorVisibility =>
        Selection.IsMultipleSelection
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility DeleteBlockersVisibility =>
        DeleteBlockers.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility RenameConflictVisibility =>
        RenameConflictTarget is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public TaxonomyManagementTermDto? RenameConflictTarget
    {
        get => _renameConflictTarget;
        private set
        {
            if (SetProperty(ref _renameConflictTarget, value))
            {
                OnPropertyChanged(nameof(CanMergeRenameConflict));
                OnPropertyChanged(nameof(RenameConflictVisibility));
            }
        }
    }

    public bool CanCreate => !IsBusy && !IsWriteBusy;

    public bool CanMerge =>
        Selection.SelectedCount >= 1 && !IsBusy && !IsWriteBusy;

    public bool CanDeleteSelection =>
        Selection.SelectedCount >= 1
        && DeleteBlockers.Count == 0
        && !IsBusy
        && !IsWriteBusy;

    public bool CanRename =>
        Selection.IsSingleSelection && !IsBusy && !IsWriteBusy;

    public bool CanDelete => CanDeleteSelection;

    public bool CanMergeRenameConflict =>
        Selection.IsSingleSelection
        && RenameConflictTarget is not null
        && !IsBusy
        && !IsWriteBusy;

    public bool CanExecuteUndo =>
        CanUndoMaintenance && !IsBusy && !IsWriteBusy;

    public bool CanUndoMaintenance
    {
        get => _canUndoMaintenance;
        private set
        {
            if (SetProperty(ref _canUndoMaintenance, value))
            {
                OnPropertyChanged(nameof(CanExecuteUndo));
            }
        }
    }

    public string UndoBannerMessage
    {
        get => _undoBannerMessage;
        private set => SetProperty(ref _undoBannerMessage, value);
    }

    public Task LoadAsync(CancellationToken cancellationToken) =>
        ReloadCurrentAsync(
            preferredSelectionId: null,
            preserveSelection: true,
            cancellationToken);

    public async Task<bool> OpenSearchTargetAsync(
        Guid termId,
        TaxonomyKind kind,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (termId == Guid.Empty || !Enum.IsDefined(kind))
            return false;

        _settingQuery = true;
        try
        {
            SelectedKind = kind;
            SearchText = string.Empty;
            ReferenceFilter = TaxonomyReferenceFilter.All;
        }
        finally
        {
            _settingQuery = false;
        }

        ClearSelectionForQueryChange();
        await ReloadCurrentAsync(
            preferredSelectionId: null,
            preserveSelection: false,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        TaxonomyManagementTermDto? target = Terms.FirstOrDefault(
            term => term.Id == termId && term.Kind == kind);
        if (target is null)
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        ReplaceSelection([target]);
        cancellationToken.ThrowIfCancellationRequested();
        return Selection.SingleSelectedTerm?.Id == termId;
    }

    public async Task OpenSearchListingAsync(
        string query,
        TaxonomyKind kind,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        cancellationToken.ThrowIfCancellationRequested();

        _settingQuery = true;
        try
        {
            SelectedKind = kind;
            SearchText = query;
            ReferenceFilter = TaxonomyReferenceFilter.All;
        }
        finally
        {
            _settingQuery = false;
        }

        ClearSelectionForQueryChange();
        await ReloadCurrentAsync(
            preferredSelectionId: null,
            preserveSelection: false,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void ReplaceSelection(
        IEnumerable<TaxonomyManagementTermDto> selectedTerms)
    {
        Selection.ReplaceFromList(selectedTerms, Terms);
        RenameConflictTarget = null;
        SetSelectionStatus();
    }

    public Task SelectAsync(
        TaxonomyManagementTermDto? term,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SelectedTerm = term;
        return Task.CompletedTask;
    }

    public Task CreateAsync(
        string? name,
        CancellationToken cancellationToken) =>
        RunWriteAsync(
            token => CreateCoreAsync(name, token),
            cancellationToken);

    private async Task CreateCoreAsync(
        string? name,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusMessage = _strings.Get(UiTextKey.TaxonomyNameRequired);
            return;
        }

        try
        {
            TaxonomyTermDto created;
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                created = await _taxonomy.CreateAsync(
                    SelectedKind,
                    name,
                    cancellationToken);
            }

            RenameConflictTarget = null;
            await ReloadCurrentAsync(
                created.Id,
                preserveSelection: false,
                cancellationToken);
            StatusMessage = _strings.Get(UiTextKey.TaxonomyCreated);
        }
        catch (ArgumentException)
        {
            StatusMessage = _strings.Get(UiTextKey.TaxonomyInvalidName);
        }
    }

    public Task RenameAsync(
        string? name,
        CancellationToken cancellationToken) =>
        RunWriteAsync(
            token => RenameCoreAsync(name, token),
            cancellationToken);

    private async Task RenameCoreAsync(
        string? name,
        CancellationToken cancellationToken)
    {
        TaxonomyManagementTermDto? selected = Selection.SingleSelectedTerm;
        if (selected is null || string.IsNullOrWhiteSpace(name))
        {
            StatusMessage = selected is null
                ? _strings.Get(UiTextKey.TaxonomySelectFirst)
                : _strings.Get(UiTextKey.TaxonomyNameRequired);
            return;
        }

        TaxonomyMutationResult result;
        try
        {
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                result = await _taxonomy.RenameAsync(
                    selected.Id,
                    name,
                    cancellationToken);
            }
        }
        catch (ArgumentException)
        {
            StatusMessage = _strings.Get(UiTextKey.TaxonomyInvalidName);
            return;
        }

        if (!result.Succeeded)
        {
            if (result.ErrorCode == "taxonomy.name_conflict")
            {
                RenameConflictTarget = await FindExactConflictAsync(
                    selected.Id,
                    name,
                    cancellationToken);
                StatusMessage = RenameConflictTarget is null
                    ? _strings.Get(UiTextKey.TaxonomyNameConflictRefresh)
                    : _strings.Get(UiTextKey.TaxonomyNameConflictCanMerge);
            }
            else
            {
                RenameConflictTarget = null;
                StatusMessage = result.ErrorCode switch
                {
                    "taxonomy.not_found" =>
                        _strings.Get(UiTextKey.TaxonomyNotFound),
                    _ => _strings.Get(UiTextKey.TaxonomyRenameFailed)
                };
            }

            return;
        }

        RenameConflictTarget = null;
        await ReloadCurrentAsync(
            selected.Id,
            preserveSelection: false,
            cancellationToken);
        StatusMessage = _strings.Get(UiTextKey.TaxonomyRenamed);
    }

    public Task MergeAsync(CancellationToken cancellationToken) =>
        RunWriteAsync(MergeCoreAsync, cancellationToken);

    private async Task MergeCoreAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<TaxonomyManagementTermDto> selected = Selection.Capture();
        if (selected.Count == 0)
        {
            StatusMessage = _strings.Get(UiTextKey.TaxonomySelectToMerge);
            return;
        }

        Guid? preselectedTargetId = RenameConflictTarget?.Id;
        TaxonomyMergeDialogResult? dialogResult = await _dialogs.ShowMergeAsync(
            selected,
            preselectedTargetId,
            cancellationToken);
        if (dialogResult is null)
        {
            return;
        }

        TaxonomyMaintenanceResult result = dialogResult.MaintenanceResult;
        if (!result.Succeeded)
        {
            StatusMessage = MaintenanceFailureMessage(
                result.ErrorCode,
                _strings.Get(UiTextKey.TaxonomyOperationMerge));
            return;
        }

        RenameConflictTarget = null;
        await ReloadCurrentAsync(
            dialogResult.TargetId,
            preserveSelection: true,
            cancellationToken);
        StatusMessage = _strings.Get(UiTextKey.TaxonomyMerged);
    }

    public Task DeleteSelectionAsync(CancellationToken cancellationToken) =>
        RunWriteAsync(DeleteSelectionCoreAsync, cancellationToken);

    private async Task DeleteSelectionCoreAsync(
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TaxonomyManagementTermDto> selected = Selection.Capture();
        if (selected.Count == 0)
        {
            StatusMessage = _strings.Get(UiTextKey.TaxonomySelectToDelete);
            return;
        }

        TaxonomyDeletePrepareResult prepared =
            await _maintenance.PrepareDeleteAsync(
                TaxonomyDeleteSelection.Create(
                    SelectedKind,
                    selected.Select(term => term.Id)),
                cancellationToken);
        if (!prepared.Succeeded || prepared.Preparation is null)
        {
            StatusMessage = MaintenanceFailureMessage(
                prepared.ErrorCode,
                _strings.Get(UiTextKey.TaxonomyOperationDelete));
            return;
        }

        if (!prepared.Preparation.CanDelete)
        {
            StatusMessage = DeleteBlockedMessage(prepared.Preparation.Blockers.Count);
            return;
        }

        if (!await _dialogs.ConfirmDeleteAsync(
                prepared.Preparation,
                cancellationToken))
        {
            return;
        }

        TaxonomyMaintenanceResult result;
        await using (IMediaOperationLease? write =
            _uiWrites?.Begin(cancellationToken))
        {
            result = await _maintenance.DeleteUnusedAsync(
                prepared.Preparation,
                cancellationToken);
        }

        if (!result.Succeeded)
        {
            StatusMessage = MaintenanceFailureMessage(
                result.ErrorCode,
                _strings.Get(UiTextKey.TaxonomyOperationDelete));
            return;
        }

        RenameConflictTarget = null;
        await ReloadCurrentAsync(
            preferredSelectionId: null,
            preserveSelection: true,
            cancellationToken);
        StatusMessage = _strings.Get(UiTextKey.TaxonomyDeleted);
    }

    public Task DeleteAsync(CancellationToken cancellationToken) =>
        DeleteSelectionAsync(cancellationToken);

    public Task UndoMaintenanceAsync(CancellationToken cancellationToken) =>
        RunWriteAsync(UndoMaintenanceCoreAsync, cancellationToken);

    private async Task UndoMaintenanceCoreAsync(
        CancellationToken cancellationToken)
    {
        TaxonomyMaintenanceUndoResult result;
        await using (IMediaOperationLease? write =
            _uiWrites?.Begin(cancellationToken))
        {
            result = await _maintenance.UndoLastAsync(cancellationToken);
        }

        if (!result.Succeeded)
        {
            StatusMessage = MaintenanceFailureMessage(
                result.ErrorCode,
                _strings.Get(UiTextKey.TaxonomyOperationUndo));
            return;
        }

        await ReloadCurrentAsync(
            preferredSelectionId: null,
            preserveSelection: true,
            cancellationToken);
        StatusMessage = _strings.Get(UiTextKey.TaxonomyUndoCompleted);
    }

    public void ReportOperationFailure() =>
        StatusMessage = _strings.Get(UiTextKey.TaxonomyOperationFailed);

    private void ClearSelectionForQueryChange()
    {
        bool hadSelection = Selection.SelectedCount > 0;
        Selection.Clear();
        RenameConflictTarget = null;
        if (hadSelection)
        {
            StatusMessage = _strings.Get(
                UiTextKey.TaxonomyQueryChangedSelectionCleared);
        }
    }

    private void QueueReload(bool preserveSelection)
    {
        long generation = Interlocked.Increment(ref _reloadGeneration);
        _ = ReloadSafeAsync(generation, preserveSelection);
    }

    private Task ReloadCurrentAsync(
        Guid? preferredSelectionId,
        bool preserveSelection,
        CancellationToken cancellationToken)
    {
        long generation = Interlocked.Increment(ref _reloadGeneration);
        return ReloadGenerationAsync(
            generation,
            preferredSelectionId,
            preserveSelection,
            cancellationToken);
    }

    private async Task ReloadGenerationAsync(
        long generation,
        Guid? preferredSelectionId,
        bool preserveSelection,
        CancellationToken cancellationToken)
    {
        await _reloadGate.WaitAsync(cancellationToken);
        IsBusy = true;
        try
        {
            TaxonomyManagementQuery query = TaxonomyManagementQuery.Create(
                SelectedKind,
                SearchText,
                ReferenceFilter,
                SortField,
                SortDirection);
            IReadOnlyList<TaxonomyManagementTermDto> terms =
                await _query.QueryAsync(query, cancellationToken);
            if (generation != Volatile.Read(ref _reloadGeneration))
            {
                return;
            }

            TermsReplacing?.Invoke(this, EventArgs.Empty);
            try
            {
                Terms.Clear();
                foreach (TaxonomyManagementTermDto term in terms)
                {
                    Terms.Add(term);
                }

                if (preserveSelection)
                {
                    Selection.Reconcile(terms);
                }
                else
                {
                    Selection.ReplaceFromList([], terms);
                }

                if (preferredSelectionId is Guid id
                    && terms.FirstOrDefault(term => term.Id == id) is { } preferred
                    && !Selection.SelectedIds.Contains(id))
                {
                    Selection.ReplaceFromList(
                        [.. Selection.Capture(), preferred],
                        terms);
                }

                NotifySelectionState();
            }
            finally
            {
                TermsReplaced?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            IsBusy = false;
            _reloadGate.Release();
        }
    }

    private async Task ReloadSafeAsync(
        long generation,
        bool preserveSelection)
    {
        try
        {
            await ReloadGenerationAsync(
                generation,
                preferredSelectionId: null,
                preserveSelection,
                CancellationToken.None);
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "TaxonomyReloadFailed");
            StatusMessage = _strings.Get(UiTextKey.TaxonomyLoadFailed);
        }
    }

    private async Task<TaxonomyManagementTermDto?> FindExactConflictAsync(
        Guid sourceId,
        string name,
        CancellationToken cancellationToken)
    {
        string normalized;
        try
        {
            normalized = TaxonomyName.Create(name).Normalized;
        }
        catch (ArgumentException)
        {
            return null;
        }

        IReadOnlyList<TaxonomyManagementTermDto> matches =
            await _query.QueryAsync(
                TaxonomyManagementQuery.Create(
                    SelectedKind,
                    null,
                    TaxonomyReferenceFilter.All,
                    TaxonomySortField.DisplayName,
                    TaxonomySortDirection.Ascending),
                cancellationToken);
        return matches.FirstOrDefault(term =>
            term.Id != sourceId
            && string.Equals(
                term.NormalizedName,
                normalized,
                StringComparison.Ordinal));
    }

    private void OnSelectionPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        NotifySelectionState();
    }

    private void NotifySelectionState()
    {
        OnPropertyChanged(nameof(SelectedTerm));
        OnPropertyChanged(nameof(DeleteBlockers));
        OnPropertyChanged(nameof(CanMerge));
        OnPropertyChanged(nameof(CanDeleteSelection));
        OnPropertyChanged(nameof(CanRename));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanMergeRenameConflict));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedReferenceCount));
        OnPropertyChanged(nameof(SelectedInboxReferenceCount));
        OnPropertyChanged(nameof(SelectedLibraryReferenceCount));
        OnPropertyChanged(nameof(SelectedDisplayName));
        OnPropertyChanged(nameof(SelectedTermInboxReferenceCount));
        OnPropertyChanged(nameof(SelectedTermLibraryReferenceCount));
        OnPropertyChanged(nameof(SelectedTermReferenceCount));
        OnPropertyChanged(nameof(EmptyInspectorVisibility));
        OnPropertyChanged(nameof(SingleInspectorVisibility));
        OnPropertyChanged(nameof(MultipleInspectorVisibility));
        OnPropertyChanged(nameof(DeleteBlockersVisibility));
        RenameCommand.NotifyCanExecuteChanged();
        MergeCommand.NotifyCanExecuteChanged();
        DeleteSelectionCommand.NotifyCanExecuteChanged();
    }

    private async Task RunWriteAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        int pending = Interlocked.Increment(ref _pendingWriteCount);
        if (pending == 1)
        {
            IsWriteBusy = true;
        }

        bool entered = false;
        try
        {
            await _writeGate.WaitAsync(cancellationToken);
            entered = true;
            await operation(cancellationToken);
        }
        finally
        {
            if (entered)
            {
                _writeGate.Release();
            }

            if (Interlocked.Decrement(ref _pendingWriteCount) == 0)
            {
                IsWriteBusy = false;
            }
        }
    }

    private void NotifyWriteCommandState()
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanMerge));
        OnPropertyChanged(nameof(CanDeleteSelection));
        OnPropertyChanged(nameof(CanRename));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanMergeRenameConflict));
        OnPropertyChanged(nameof(CanExecuteUndo));
        CreateCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        MergeCommand.NotifyCanExecuteChanged();
        DeleteSelectionCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
    }

    private void SetSelectionStatus()
    {
        StatusMessage = DeleteBlockers.Count > 0
            ? DeleteBlockedMessage(DeleteBlockers.Count)
            : string.Empty;
    }

    private void OnUndoStateChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        UpdateUndoState();
    }

    private void UpdateUndoState()
    {
        TaxonomyMaintenanceUndoState state = _maintenance.UndoState;
        CanUndoMaintenance = state.IsAvailable;
        UndoBannerMessage = state.IsAvailable
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.TaxonomyUndoBannerFormat),
                state.AffectedOwnerCount,
                state.AffectedTermCount)
            : string.Empty;
        UndoCommand?.NotifyCanExecuteChanged();
    }

    private string DeleteBlockedMessage(int blockerCount) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.TaxonomyDeleteBlockedFormat),
            blockerCount);

    private string MaintenanceFailureMessage(
        string? errorCode,
        string operation) => errorCode switch
        {
            TaxonomyMaintenanceErrorCodes.SelectionInvalid =>
                _strings.Get(UiTextKey.TaxonomyErrorSelectionInvalid),
            TaxonomyMaintenanceErrorCodes.NotFound =>
                _strings.Get(UiTextKey.TaxonomyErrorNotFound),
            TaxonomyMaintenanceErrorCodes.KindMismatch =>
                _strings.Get(UiTextKey.TaxonomyErrorKindMismatch),
            TaxonomyMaintenanceErrorCodes.TargetInvalid =>
                _strings.Get(UiTextKey.TaxonomyErrorTargetInvalid),
            TaxonomyMaintenanceErrorCodes.NameInvalid =>
                _strings.Get(UiTextKey.TaxonomyErrorNameInvalid),
            TaxonomyMaintenanceErrorCodes.NameConflict =>
                _strings.Get(UiTextKey.TaxonomyErrorNameConflict),
            TaxonomyMaintenanceErrorCodes.PreviewStale =>
                _strings.Get(UiTextKey.TaxonomyErrorPreviewStale),
            TaxonomyMaintenanceErrorCodes.DeleteInUse =>
                _strings.Get(UiTextKey.TaxonomyErrorDeleteInUse),
            TaxonomyMaintenanceErrorCodes.UndoUnavailable =>
                _strings.Get(UiTextKey.TaxonomyErrorUndoUnavailable),
            TaxonomyMaintenanceErrorCodes.UndoConflict =>
                _strings.Get(UiTextKey.TaxonomyErrorUndoConflict),
            _ => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.TaxonomyMaintenanceFailedFormat),
                operation)
        };

}
