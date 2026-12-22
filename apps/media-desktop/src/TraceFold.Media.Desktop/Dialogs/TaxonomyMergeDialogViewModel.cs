using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed record TaxonomyMergePreviewDisplayRow(
    string LocationLabel,
    string VisibleName,
    string BeforeSummary,
    string AfterSummary);

public sealed class TaxonomyMergeDialogViewModel : ObservableObject
{
    private static readonly TaxonomyMergePreviewDto EmptyPreview =
        new([], 0, 0, false,
            TaxonomyMaintenanceErrorCodes.SelectionInvalid);

    private readonly IReadOnlyList<TaxonomyManagementTermDto> _selectedTerms;
    private readonly Guid? _preselectedTargetId;
    private readonly ITaxonomyManagementQueryService _query;
    private readonly ITaxonomyMaintenanceService _maintenance;
    private readonly IUiStringProvider _strings;
    private readonly IUiWriteGate? _uiWrites;
    private CancellationTokenSource? _prepareCancellation;
    private long _prepareGeneration;
    private long _searchGeneration;
    private string _targetSearchText = string.Empty;
    private TaxonomyManagementTermDto? _target;
    private bool _renameTarget;
    private string _finalNameText = string.Empty;
    private TaxonomyMergePreparation? _preparation;
    private TaxonomyMergePreviewDto _preview = EmptyPreview;
    private string _statusMessage = string.Empty;
    private bool _isPreparing;
    private bool _isSubmitting;
    private TaxonomyMaintenanceResult? _lastResult;

    public TaxonomyMergeDialogViewModel(
        IReadOnlyList<TaxonomyManagementTermDto> selectedTerms,
        Guid? preselectedTargetId,
        ITaxonomyManagementQueryService query,
        ITaxonomyMaintenanceService maintenance,
        IUiStringProvider strings,
        IUiWriteGate? uiWrites = null)
    {
        ArgumentNullException.ThrowIfNull(selectedTerms);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(maintenance);
        ArgumentNullException.ThrowIfNull(strings);
        if (selectedTerms.Count == 0
            || selectedTerms.Any(term => term.Id == Guid.Empty)
            || selectedTerms.Select(term => term.Id).Distinct().Count()
                != selectedTerms.Count
            || selectedTerms.Select(term => term.Kind).Distinct().Count() != 1)
        {
            throw new ArgumentException(
                "The taxonomy merge selection is invalid.",
                nameof(selectedTerms));
        }

        if (preselectedTargetId == Guid.Empty)
        {
            throw new ArgumentException(
                "The preselected taxonomy target is invalid.",
                nameof(preselectedTargetId));
        }

        _selectedTerms = selectedTerms.ToArray();
        _preselectedTargetId = preselectedTargetId;
        _query = query;
        _maintenance = maintenance;
        _strings = strings;
        _uiWrites = uiWrites;
        ApplyCommand = new AsyncRelayCommand(
            async token => await ApplyAsync(token),
            () => CanApply);
    }

    public TaxonomyKind Kind => _selectedTerms[0].Kind;

    public bool HasPreselectedTarget => _preselectedTargetId.HasValue;

    public IReadOnlyList<TaxonomyManagementTermDto> SelectedTerms =>
        _selectedTerms;

    public ObservableCollection<TaxonomyManagementTermDto> TargetResults
        { get; } = [];

    public ObservableCollection<TaxonomyManagementTermDto> Sources
        { get; } = [];

    public ObservableCollection<TaxonomyMergePreviewDisplayRow>
        PreviewDisplayRows { get; } = [];

    public IAsyncRelayCommand ApplyCommand { get; }

    public string TargetSearchText
    {
        get => _targetSearchText;
        private set => SetProperty(ref _targetSearchText, value);
    }

    public TaxonomyManagementTermDto? Target
    {
        get => _target;
        private set => SetProperty(ref _target, value);
    }

    public bool RenameTarget
    {
        get => _renameTarget;
        set
        {
            if (SetProperty(ref _renameTarget, value))
            {
                ClearSuccessfulResult();
                RefreshPreview();
            }
        }
    }

    public string FinalNameText
    {
        get => _finalNameText;
        set
        {
            value ??= string.Empty;
            if (SetProperty(ref _finalNameText, value))
            {
                ClearSuccessfulResult();
                RefreshPreview();
            }
        }
    }

    public TaxonomyMergePreparation? Preparation
    {
        get => _preparation;
        private set => SetProperty(ref _preparation, value);
    }

    public TaxonomyMergePreviewDto Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                ReplacePreviewDisplayRows();
                OnPropertyChanged(nameof(PreviewRows));
                OnPropertyChanged(nameof(AffectedInboxCount));
                OnPropertyChanged(nameof(AffectedLibraryCount));
                OnPropertyChanged(nameof(AffectedTotalCount));
                NotifyApplyState();
            }
        }
    }

    public IReadOnlyList<TaxonomyMergePreviewRowDto> PreviewRows =>
        Preview.Rows;

    public int AffectedInboxCount => Preview.InboxAffectedCount;

    public int AffectedLibraryCount => Preview.LibraryAffectedCount;

    public int AffectedTotalCount =>
        checked(AffectedInboxCount + AffectedLibraryCount);

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsPreparing
    {
        get => _isPreparing;
        private set
        {
            if (SetProperty(ref _isPreparing, value))
            {
                NotifyApplyState();
            }
        }
    }

    public bool IsSubmitting
    {
        get => _isSubmitting;
        private set
        {
            if (SetProperty(ref _isSubmitting, value))
            {
                NotifyApplyState();
            }
        }
    }

    public TaxonomyMaintenanceResult? LastResult
    {
        get => _lastResult;
        private set
        {
            if (SetProperty(ref _lastResult, value))
            {
                NotifyApplyState();
            }
        }
    }

    public bool CanApply =>
        !IsPreparing
        && !IsSubmitting
        && LastResult?.Succeeded != true
        && Preparation is not null
        && Preview.CanApply;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await SearchTargetsAsync(string.Empty, cancellationToken);
        if (_preselectedTargetId is not Guid targetId)
        {
            return;
        }

        TaxonomyManagementTermDto? target = TargetResults.FirstOrDefault(
            term => term.Id == targetId);
        if (target is null)
        {
            StatusMessage = _strings.Get(
                UiTextKey.TaxonomyMergePreselectedMissing);
            return;
        }

        await SelectTargetAsync(target, cancellationToken);
    }

    public async Task SearchTargetsAsync(
        string? searchText,
        CancellationToken cancellationToken)
    {
        string normalizedSearch = string.IsNullOrWhiteSpace(searchText)
            ? string.Empty
            : searchText.Trim();
        TargetSearchText = normalizedSearch;
        long generation = Interlocked.Increment(ref _searchGeneration);
        IReadOnlyList<TaxonomyManagementTermDto> results =
            await _query.QueryAsync(
                TaxonomyManagementQuery.Create(
                    Kind,
                    normalizedSearch,
                    TaxonomyReferenceFilter.All,
                    TaxonomySortField.DisplayName,
                    TaxonomySortDirection.Ascending),
                cancellationToken);
        if (generation != Volatile.Read(ref _searchGeneration))
        {
            return;
        }

        TargetResults.Clear();
        foreach (TaxonomyManagementTermDto result in results.Where(
                     term => term.Kind == Kind))
        {
            TargetResults.Add(result);
        }
    }

    public async Task SelectTargetAsync(
        TaxonomyManagementTermDto? target,
        CancellationToken cancellationToken)
    {
        long generation = Interlocked.Increment(ref _prepareGeneration);
        var nextCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        CancellationTokenSource? previous = Interlocked.Exchange(
            ref _prepareCancellation,
            nextCancellation);
        previous?.Cancel();
        previous?.Dispose();

        Target = target;
        Sources.Clear();
        Preparation = null;
        Preview = EmptyPreview;
        LastResult = null;
        if (target is null)
        {
            StatusMessage = _strings.Get(UiTextKey.TaxonomyMergeSelectTarget);
            FinishPreparation(nextCancellation, generation);
            return;
        }

        if (target.Kind != Kind)
        {
            StatusMessage = _strings.Get(
                UiTextKey.TaxonomyMergeSameKindRequired);
            FinishPreparation(nextCancellation, generation);
            return;
        }

        foreach (TaxonomyManagementTermDto source in _selectedTerms.Where(
                     term => term.Id != target.Id))
        {
            Sources.Add(source);
        }

        _finalNameText = target.DisplayName;
        OnPropertyChanged(nameof(FinalNameText));
        if (Sources.Count == 0)
        {
            StatusMessage = _strings.Get(
                UiTextKey.TaxonomyMergeSourceRequired);
            FinishPreparation(nextCancellation, generation);
            return;
        }

        IsPreparing = true;
        try
        {
            TaxonomyMergeSelection selection = TaxonomyMergeSelection.Create(
                Kind,
                Sources.Select(source => source.Id),
                target.Id);
            TaxonomyMergePrepareResult result =
                await _maintenance.PrepareMergeAsync(
                    selection,
                    nextCancellation.Token);
            if (generation != Volatile.Read(ref _prepareGeneration))
            {
                return;
            }

            if (!result.Succeeded || result.Preparation is null)
            {
                StatusMessage = ErrorMessage(result.ErrorCode);
                return;
            }

            Preparation = result.Preparation;
            RefreshPreview();
        }
        catch (OperationCanceledException)
            when (nextCancellation.IsCancellationRequested
                  && !cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (generation == Volatile.Read(ref _prepareGeneration))
            {
                StatusMessage = ErrorMessage(
                    TaxonomyMaintenanceErrorCodes.PersistenceFailed);
            }
        }
        finally
        {
            FinishPreparation(nextCancellation, generation);
        }
    }

    public async Task<TaxonomyMaintenanceResult?> ApplyAsync(
        CancellationToken cancellationToken)
    {
        TaxonomyMergePreparation? preparation = Preparation;
        if (!CanApply || preparation is null)
        {
            StatusMessage = ErrorMessage(Preview.ErrorCode);
            return null;
        }

        IsSubmitting = true;
        try
        {
            string? finalName = RenameTarget ? FinalNameText : null;
            TaxonomyMaintenanceResult result;
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                result = await _maintenance.ApplyMergeAsync(
                    preparation,
                    finalName,
                    cancellationToken);
            }

            LastResult = result;
            StatusMessage = result.Succeeded
                ? string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.TaxonomyMergeCompletedFormat),
                    result.ChangedInboxCount,
                    result.ChangedLibraryCount)
                : ErrorMessage(result.ErrorCode);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.TaxonomyMergeCancelled);
            return null;
        }
        catch (Exception)
        {
            StatusMessage = ErrorMessage(
                TaxonomyMaintenanceErrorCodes.PersistenceFailed);
            var failure = new TaxonomyMaintenanceResult(
                false,
                0,
                0,
                0,
                false,
                TaxonomyMaintenanceErrorCodes.PersistenceFailed);
            LastResult = failure;
            return failure;
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    public string ErrorMessage(string? errorCode) => errorCode switch
    {
        TaxonomyMaintenanceErrorCodes.SelectionInvalid =>
            _strings.Get(UiTextKey.TaxonomyMergeErrorSelectionInvalid),
        TaxonomyMaintenanceErrorCodes.NotFound =>
            _strings.Get(UiTextKey.TaxonomyMergeErrorNotFound),
        TaxonomyMaintenanceErrorCodes.KindMismatch =>
            _strings.Get(UiTextKey.TaxonomyMergeErrorKindMismatch),
        TaxonomyMaintenanceErrorCodes.TargetInvalid =>
            _strings.Get(UiTextKey.TaxonomyMergeErrorTargetInvalid),
        TaxonomyMaintenanceErrorCodes.NameInvalid =>
            _strings.Get(UiTextKey.TaxonomyMergeErrorNameInvalid),
        TaxonomyMaintenanceErrorCodes.NameConflict =>
            _strings.Get(UiTextKey.TaxonomyMergeErrorNameConflict),
        TaxonomyMaintenanceErrorCodes.PreviewStale =>
            _strings.Get(UiTextKey.TaxonomyMergeErrorPreviewStale),
        _ => _strings.Get(UiTextKey.TaxonomyMergeErrorIncomplete)
    };

    public void ReportOperationFailure() =>
        StatusMessage = ErrorMessage(
            TaxonomyMaintenanceErrorCodes.PersistenceFailed);

    private void RefreshPreview()
    {
        if (Preparation is null)
        {
            NotifyApplyState();
            return;
        }

        try
        {
            Preview = _maintenance.PreviewMerge(
                Preparation,
                RenameTarget ? FinalNameText : null);
            StatusMessage = Preview.CanApply
                ? string.Empty
                : ErrorMessage(Preview.ErrorCode);
        }
        catch (Exception)
        {
            Preview = new TaxonomyMergePreviewDto(
                [],
                0,
                0,
                false,
                TaxonomyMaintenanceErrorCodes.PersistenceFailed);
            StatusMessage = ErrorMessage(Preview.ErrorCode);
        }
    }

    private void ClearSuccessfulResult()
    {
        if (LastResult?.Succeeded == true)
        {
            LastResult = null;
        }
    }

    private void ReplacePreviewDisplayRows()
    {
        PreviewDisplayRows.Clear();
        foreach (TaxonomyMergePreviewRowDto row in Preview.Rows)
        {
            PreviewDisplayRows.Add(new TaxonomyMergePreviewDisplayRow(
                row.Owner.Kind == MetadataOwnerKind.InboxItem
                    ? _strings.Get(UiTextKey.TaxonomyMergeLocationInbox)
                    : _strings.Get(UiTextKey.TaxonomyMergeLocationLibrary),
                row.VisibleName,
                DescribeRelevantTerms(row.Before),
                DescribeRelevantTerms(row.After)));
        }
    }

    private string DescribeRelevantTerms(TaxonomyAssignmentSnapshot assignment)
    {
        IEnumerable<Guid> ids = Kind switch
        {
            TaxonomyKind.Author => assignment.AuthorIds,
            TaxonomyKind.Series => assignment.SeriesId is Guid seriesId
                ? [seriesId]
                : [],
            TaxonomyKind.Tag => assignment.TagIds,
            _ => []
        };
        Dictionary<Guid, string> visibleNames = Sources
            .Append(Target)
            .Where(term => term is not null)
            .Cast<TaxonomyManagementTermDto>()
            .GroupBy(term => term.Id)
            .ToDictionary(group => group.Key, group => group.First().DisplayName);
        if (Target is not null && RenameTarget && Preview.CanApply)
        {
            visibleNames[Target.Id] = TaxonomyName.Create(FinalNameText).Display;
        }

        string[] relevant = ids
            .Where(visibleNames.ContainsKey)
            .Select(id => visibleNames[id])
            .ToArray();
        return relevant.Length == 0
            ? _strings.Get(UiTextKey.TaxonomyMergeNoRelevantTerms)
            : string.Join(
                _strings.Get(UiTextKey.CommonListSeparator),
                relevant);
    }

    private void FinishPreparation(
        CancellationTokenSource cancellation,
        long generation)
    {
        if (generation == Volatile.Read(ref _prepareGeneration))
        {
            IsPreparing = false;
            Interlocked.CompareExchange(
                ref _prepareCancellation,
                null,
                cancellation);
        }

        cancellation.Dispose();
    }

    private void NotifyApplyState()
    {
        OnPropertyChanged(nameof(CanApply));
        ApplyCommand.NotifyCanExecuteChanged();
    }
}
