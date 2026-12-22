using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class LibraryMissingRecordsViewModel : ObservableObject
{
    private readonly IUiStringProvider _strings;
    private string _candidateComparisonText = string.Empty;
    private bool _isCandidateChecking;
    private Visibility _candidateComparisonVisibility = Visibility.Collapsed;
    private LibraryMissingReassociationProposal? _reassociationProposal;
    private string _reassociationText = string.Empty;
    private bool _isReassociating;
    private Visibility _reassociationVisibility = Visibility.Collapsed;

    public LibraryMissingRecordsViewModel(IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
        _strings = strings;
    }

    public ObservableCollection<LibraryMissingRecordViewModel> Items { get; } = [];

    public string? ExpectedLibraryDirectory { get; private set; }

    public int TotalCount { get; private set; }

    public string CountText =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.LibraryMissingRecordsCount),
            TotalCount);

    public Visibility EmptyVisibility =>
        TotalCount == 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool CanRemove =>
        SelectedItem is not null
        && !IsCandidateChecking
        && SelectedItem.EntryKind == LibraryAssetEntryKind.File
        && SelectedItem.ExpectedLifecycleVersion is > 0
        && !string.IsNullOrWhiteSpace(ExpectedLibraryDirectory);

    public bool CanCompareCandidate =>
        SelectedItem is not null
        && !IsCandidateChecking
        && !IsReassociating
        && SelectedItem.ExpectedLifecycleVersion is > 0
        && !string.IsNullOrWhiteSpace(ExpectedLibraryDirectory);

    public bool CanConfirmReassociation =>
        _reassociationProposal is not null
        && !IsCandidateChecking
        && !IsReassociating;

    public LibraryMissingReassociationProposal? ReassociationProposal =>
        _reassociationProposal;

    public bool IsCandidateChecking
    {
        get => _isCandidateChecking;
        private set
        {
            if (!SetProperty(ref _isCandidateChecking, value))
                return;
            OnPropertyChanged(nameof(CanRemove));
            OnPropertyChanged(nameof(CanCompareCandidate));
            OnPropertyChanged(nameof(CanConfirmReassociation));
        }
    }

    public bool IsReassociating
    {
        get => _isReassociating;
        private set
        {
            if (!SetProperty(ref _isReassociating, value))
                return;
            OnPropertyChanged(nameof(CanRemove));
            OnPropertyChanged(nameof(CanCompareCandidate));
            OnPropertyChanged(nameof(CanConfirmReassociation));
        }
    }

    public string CandidateComparisonText
    {
        get => _candidateComparisonText;
        private set => SetProperty(ref _candidateComparisonText, value);
    }

    public Visibility CandidateComparisonVisibility
    {
        get => _candidateComparisonVisibility;
        private set => SetProperty(ref _candidateComparisonVisibility, value);
    }

    public string ReassociationText
    {
        get => _reassociationText;
        private set => SetProperty(ref _reassociationText, value);
    }

    public Visibility ReassociationVisibility
    {
        get => _reassociationVisibility;
        private set => SetProperty(ref _reassociationVisibility, value);
    }

    [ObservableProperty]
    public partial LibraryMissingRecordViewModel? SelectedItem { get; set; }

    public bool Apply(LibraryMissingRecordListDto result)
    {
        ArgumentNullException.ThrowIfNull(result);
        ClearCandidateComparison();
        Guid? selectedId = SelectedItem?.AssetId;
        Dictionary<Guid, LibraryMissingRecordViewModel> existing = Items
            .ToDictionary(item => item.AssetId);
        var refreshed = new List<LibraryMissingRecordViewModel>(result.Items.Count);
        foreach (LibraryMissingRecordDto record in result.Items)
        {
            if (existing.TryGetValue(record.AssetId, out LibraryMissingRecordViewModel? item)
                && item.ContentsEqual(record))
            {
                refreshed.Add(item);
            }
            else
            {
                refreshed.Add(new LibraryMissingRecordViewModel(record, _strings));
            }
        }

        bool changed = !Items.SequenceEqual(refreshed);
        if (changed)
        {
            Items.Clear();
            foreach (LibraryMissingRecordViewModel item in refreshed)
            {
                Items.Add(item);
            }
        }

        bool rootChanged = !StringComparer.OrdinalIgnoreCase.Equals(
            ExpectedLibraryDirectory,
            result.ExpectedLibraryDirectory);
        int previousCount = TotalCount;
        ExpectedLibraryDirectory = result.ExpectedLibraryDirectory;
        TotalCount = result.TotalCount;
        SelectedItem = selectedId.HasValue
            ? Items.FirstOrDefault(item => item.AssetId == selectedId.Value)
            : null;
        if (changed || rootChanged || previousCount != TotalCount)
        {
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(EmptyVisibility));
            OnPropertyChanged(nameof(CanRemove));
        }

        return changed || rootChanged || previousCount != TotalCount;
    }

    public void Clear()
    {
        ClearCandidateComparison();
        if (Items.Count > 0)
        {
            Items.Clear();
        }

        ExpectedLibraryDirectory = null;
        TotalCount = 0;
        SelectedItem = null;
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(CanRemove));
    }

    partial void OnSelectedItemChanged(LibraryMissingRecordViewModel? value)
    {
        _ = value;
        ClearCandidateComparison();
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanCompareCandidate));
    }

    public void BeginCandidateComparison()
    {
        CandidateComparisonText =
            _strings.Get(UiTextKey.LibraryMissingRecordCandidateChecking);
        CandidateComparisonVisibility = Visibility.Visible;
        IsCandidateChecking = true;
    }

    public void EndCandidateComparison()
    {
        IsCandidateChecking = false;
    }

    public void CancelCandidateComparison()
    {
        CandidateComparisonText =
            _strings.Get(UiTextKey.LibraryMissingRecordCandidateCancelled);
        CandidateComparisonVisibility = Visibility.Visible;
        IsCandidateChecking = false;
    }

    public void FailCandidateComparison()
    {
        CandidateComparisonText =
            _strings.Get(UiTextKey.LibraryMissingRecordCandidateUnverifiable);
        CandidateComparisonVisibility = Visibility.Visible;
        IsCandidateChecking = false;
    }

    public void ApplyCandidateComparison(
        LibraryMissingRecordComparisonResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        string outcome = result.Status switch
        {
            LibraryMissingCandidateComparisonStatus.Match =>
                _strings.Get(UiTextKey.LibraryMissingRecordCandidateMatch),
            LibraryMissingCandidateComparisonStatus.Mismatch =>
                _strings.Get(UiTextKey.LibraryMissingRecordCandidateMismatch),
            _ => _strings.Get(
                UiTextKey.LibraryMissingRecordCandidateUnverifiable)
        };
        var lines = new List<string> { outcome };
        if (result.ExpectedSize is long expectedSize
            && result.ExpectedSha256 is string expectedSha)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibraryMissingRecordCandidateExpectedFormat),
                expectedSize,
                expectedSha));
        }
        if (result.CandidateSize is long candidateSize
            && result.CandidateSha256 is string candidateSha)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibraryMissingRecordCandidateActualFormat),
                candidateSize,
                candidateSha));
        }
        if (!string.IsNullOrWhiteSpace(result.CandidatePath))
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibraryMissingRecordCandidatePathFormat),
                result.CandidatePath));
        }
        if (!string.IsNullOrWhiteSpace(result.ErrorCode))
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibraryMissingRecordCandidateReasonFormat),
                result.ErrorCode));
        }
        if (result.ReassociationErrorCode is string eligibilityError)
        {
            lines.Add(ReassociationEligibilityText(
                eligibilityError));
        }
        CandidateComparisonText = string.Join(
            Environment.NewLine,
            lines);
        CandidateComparisonVisibility = Visibility.Visible;
        IsCandidateChecking = false;
        ClearReassociationProposal();
        if (result.Status
                == LibraryMissingCandidateComparisonStatus.Match
            && result.ReassociationEligible
            && SelectedItem is { } selected
            && selected.AssetId == result.AssetId
            && result.CandidateRelativePath is string target
            && result.CandidateSize is long size
            && result.CandidateSha256 is string sha256)
        {
            _reassociationProposal =
                new LibraryMissingReassociationProposal(
                    selected.AssetId,
                    selected.ActualFilename,
                    selected.DisplayName,
                    ExpectedLibraryDirectory!,
                    selected.RelativePath,
                    target,
                    selected.ExpectedMetadataVersion,
                    selected.ExpectedLifecycleVersion!.Value,
                    size,
                    sha256,
                    result.CandidatePath!);
            ReassociationText = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateProposalFormat),
                selected.RelativePath,
                target);
            ReassociationVisibility = Visibility.Visible;
            OnPropertyChanged(nameof(ReassociationProposal));
            OnPropertyChanged(nameof(CanConfirmReassociation));
        }
    }

    public void BeginReassociation()
    {
        IsReassociating = true;
    }

    public void EndReassociation()
    {
        IsReassociating = false;
    }

    public void ShowReassociationError(string message)
    {
        _reassociationProposal = null;
        ReassociationText = message;
        ReassociationVisibility = Visibility.Visible;
        IsReassociating = false;
        OnPropertyChanged(nameof(ReassociationProposal));
        OnPropertyChanged(nameof(CanConfirmReassociation));
    }

    public void ClearAfterReassociation()
    {
        ClearReassociationProposal();
        IsReassociating = false;
    }

    public void ClearCandidateComparisonState()
    {
        ClearCandidateComparison();
    }

    private void ClearCandidateComparison()
    {
        CandidateComparisonText = string.Empty;
        CandidateComparisonVisibility = Visibility.Collapsed;
        if (IsCandidateChecking)
            IsCandidateChecking = false;
        ClearReassociationProposal();
    }

    private void ClearReassociationProposal()
    {
        _reassociationProposal = null;
        ReassociationText = string.Empty;
        ReassociationVisibility = Visibility.Collapsed;
        OnPropertyChanged(nameof(ReassociationProposal));
        OnPropertyChanged(nameof(CanConfirmReassociation));
    }

    private string ReassociationEligibilityText(string errorCode) =>
        errorCode switch
        {
            LibraryMissingReassociationErrorCodes
                .TargetOutsideRoot =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateOutsideRoot),
            LibraryMissingReassociationErrorCodes
                .TargetNotDirectChild =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateNestedPath),
            LibraryMissingReassociationErrorCodes
                .ExtensionMismatch =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateExtensionMismatch),
            _ => _strings.Get(
                UiTextKey.LibraryMissingReassociateUnsupported)
        };
}

public sealed record LibraryMissingReassociationProposal(
    Guid AssetId,
    string ExpectedActualFilename,
    string ExpectedDisplayName,
    string ExpectedLibraryDirectory,
    string ExpectedRelativePath,
    string TargetRelativePath,
    long ExpectedMetadataVersion,
    long ExpectedLifecycleVersion,
    long ExpectedSize,
    string ExpectedSha256,
    string CandidatePath);
