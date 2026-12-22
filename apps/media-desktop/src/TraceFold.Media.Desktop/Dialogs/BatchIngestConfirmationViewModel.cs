using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed record BatchIngestReviewRow(string StatusText, string NameText);

public sealed partial class BatchIngestConfirmationViewModel : ObservableObject
{
    private const int PageSize = 20;
    private readonly IUiStringProvider _strings;
    private readonly BatchIngestPreviewItemDto[] _all;
    private readonly BatchIngestPreviewItemDto[] _ready;
    private int _start;

    private BatchIngestPreviewItemDto[] Scope => OnlyReady ? _ready : _all;

    public BatchIngestConfirmationViewModel(
        BatchIngestPreviewDto preview,
        IUiStringProvider strings,
        DesktopSpaceIdentityPresentation spaceIdentity)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(spaceIdentity);
        ReadyText = Format(
            strings,
            UiTextKey.BatchIngestReadyCount,
            preview.ReadyCount);
        RequiresProcessingText = Format(
            strings,
            UiTextKey.BatchIngestRequiresProcessingCount,
            preview.RequiresProcessingCount);
        ConflictText = Format(
            strings,
            UiTextKey.BatchIngestConflictCount,
            preview.ConflictCount);
        RecoveryText = Format(
            strings,
            UiTextKey.BatchIngestRecoveryBlockedCount,
            preview.RecoveryBlockedCount);
        ChangedText = Format(
            strings,
            UiTextKey.BatchIngestChangedCount,
            preview.ChangedOrInvalidCount);
        _strings = strings;
        SpaceIdentity = spaceIdentity;
        _all = preview.Items.OrderBy(item => item.Ordinal).ToArray();
        _ready = _all.Where(item => item.Category == BatchIngestPreviewCategory.Ready).ToArray();
        CanConfirm = _ready.Length > 0;
        UpdatePage();
    }

    public string ReadyText { get; }

    public string RequiresProcessingText { get; }

    public string ConflictText { get; }

    public string RecoveryText { get; }

    public string ChangedText { get; }

    public DesktopSpaceIdentityPresentation SpaceIdentity { get; }

    public string TargetSpaceHeading =>
        _strings.Get(UiTextKey.BatchIngestTargetSpaceHeading);

    public string TargetSpaceNameLabel =>
        _strings.Get(UiTextKey.BatchIngestTargetSpaceNameLabel);

    public string TargetSpaceIdLabel =>
        _strings.Get(UiTextKey.BatchIngestTargetSpaceIdLabel);

    public string TargetSpaceHelp =>
        _strings.Get(UiTextKey.BatchIngestTargetSpaceHelp);

    public string ConfirmHelpText => _strings.Get(CanConfirm
        ? UiTextKey.BatchIngestConfirmAvailableHelp
        : UiTextKey.BatchIngestConfirmUnavailableHelp);

    public bool CanConfirm { get; }

    [ObservableProperty]
    public partial bool OnlyReady { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<BatchIngestReviewRow> ReviewRows { get; private set; } = [];

    [ObservableProperty]
    public partial string ReviewRange { get; private set; } = string.Empty;

    partial void OnOnlyReadyChanged(bool value)
    {
        _start = 0;
        UpdatePage();
    }

    private bool CanPreviousPage() => _start > 0;

    private bool CanNextPage() => Scope.Length - _start > PageSize;

    [RelayCommand(CanExecute = nameof(CanPreviousPage))]
    private void PreviousPage()
    {
        if (!CanPreviousPage())
            return;
        _start -= PageSize;
        UpdatePage();
    }

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    private void NextPage()
    {
        if (!CanNextPage())
            return;
        _start += PageSize;
        UpdatePage();
    }

    private void UpdatePage()
    {
        var scope = Scope;
        int count = Math.Min(PageSize, scope.Length - _start);
        var rows = new BatchIngestReviewRow[count];
        for (int i = 0; i < count; i++)
        {
            var item = scope[_start + i];
            string status = _strings.Get(item.Category switch
            {
                BatchIngestPreviewCategory.Ready => UiTextKey.BatchIngestReviewReady,
                BatchIngestPreviewCategory.RequiresProcessing => UiTextKey.BatchIngestReviewProcessing,
                BatchIngestPreviewCategory.ConflictBlocked => UiTextKey.BatchIngestReviewConflict,
                BatchIngestPreviewCategory.RecoveryBlocked => UiTextKey.BatchIngestReviewRecovery,
                _ => UiTextKey.BatchIngestReviewChanged
            });
            string label = string.Format(CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.BatchIngestReviewRowFormat), (long)item.Ordinal + 1, status);
            string name = item.SafeName;
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\')
                || name.Any(char.IsControl))
            {
                name = _strings.Get(UiTextKey.BatchIngestReviewNoName);
            }
            rows[i] = new(label, name);
        }

        ReviewRows = rows;
        ReviewRange = count == 0
            ? _strings.Get(OnlyReady ? UiTextKey.BatchIngestReviewNoneReady : UiTextKey.BatchIngestReviewEmpty)
            : string.Format(CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.BatchIngestReviewRangeFormat),
                _start + 1, _start + count, scope.Length);
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
    }

    private static string Format(
        IUiStringProvider strings,
        string key,
        int count) =>
        string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(key),
            count);
}
