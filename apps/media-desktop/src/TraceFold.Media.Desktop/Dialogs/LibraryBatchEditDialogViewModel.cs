using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

public enum LibraryBatchEditTab
{
    Metadata,
    Naming
}

public sealed partial class LibraryBatchEditDialogViewModel : ObservableObject
{
    private readonly ILibraryBatchEditorService _editorService;
    private readonly IUiStringProvider _strings;
    private readonly IReadOnlyList<LibrarySelectionEntry> _selection;
    private readonly IUiWriteGate? _uiWrites;

    public LibraryBatchEditDialogViewModel(
        ILibraryBatchEditorService editorService,
        ILibraryBatchPreviewService previewService,
        INamingPresetService presetService,
        ITaxonomySearchService taxonomy,
        IUiStringProvider strings,
        LibraryBatchEditorDto editor,
        IUiWriteGate? uiWrites = null)
    {
        ArgumentNullException.ThrowIfNull(editorService);
        ArgumentNullException.ThrowIfNull(previewService);
        ArgumentNullException.ThrowIfNull(presetService);
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(editor);
        if (editor.Assets.Count == 0)
        {
            throw new ArgumentException("The formal selection cannot be empty.", nameof(editor));
        }

        _editorService = editorService;
        _strings = strings;
        _uiWrites = uiWrites;
        _selection = editor.Assets
            .OrderBy(asset => asset.Selection.Ordinal)
            .Select(asset => asset.Selection)
            .ToArray();
        Metadata = new LibraryMetadataDraftViewModel(taxonomy, strings);
        Metadata.Load(editor);
        Naming = new LibraryNamingDraftViewModel(
            presetService,
            previewService,
            strings,
            editor,
            MetadataDraftOrNull,
            existingTermsProvider: () => Metadata.ExistingTermSnapshots,
            uiWrites: uiWrites);
        Metadata.DraftChanged += OnDraftChanged;
        Naming.PreviewChanged += OnPreviewChanged;
        ApplyCommand = new AsyncRelayCommand(
            ApplyAsync,
            () => CanApply);
        Naming.RefreshPreview();
    }

    public LibraryMetadataDraftViewModel Metadata { get; }

    public LibraryNamingDraftViewModel Naming { get; }

    public IAsyncRelayCommand ApplyCommand { get; }

    public int SelectedCount => _selection.Count;

    [ObservableProperty]
    public partial LibraryBatchEditTab SelectedTab { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasFocusedProblem { get; private set; }

    [ObservableProperty]
    public partial bool IsSubmitting { get; private set; }

    [ObservableProperty]
    public partial LibraryBatchApplyResult? LastResult { get; private set; }

    public bool CanApply =>
        !IsSubmitting
        && Metadata.TryBuildDraft(out _, out _)
        && Naming.CanApply;

    public int WarningCount => Naming.WarningCount;

    public int ErrorCount => Naming.ErrorCount;

    public IReadOnlyList<LibraryBatchPreviewRowDto> PreviewRows =>
        Naming.PreviewRows;

    public string ErrorMessage(string? errorCode) => errorCode switch
    {
        "library.batch.version_conflict" =>
            _strings.Get(UiTextKey.LibraryBatchErrorVersionConflict),
        "library.batch.selection_missing" =>
            _strings.Get(UiTextKey.LibraryBatchErrorSelectionMissing),
        "library.batch.preview_invalid" =>
            _strings.Get(UiTextKey.LibraryBatchDialogPreviewInvalid),
        "library.batch.persistence_failed" =>
            _strings.Get(UiTextKey.LibraryBatchDialogPersistenceFailed),
        "naming.empty" => _strings.Get(UiTextKey.NamingErrorEmpty),
        "naming.too_long" => _strings.Get(UiTextKey.NamingErrorTooLong),
        "naming.placeholder_missing" =>
            _strings.Get(UiTextKey.NamingErrorPlaceholderMissing),
        "naming.sequence_invalid" =>
            _strings.Get(UiTextKey.NamingErrorSequenceInvalid),
        "naming.replace_search_empty" =>
            _strings.Get(UiTextKey.NamingErrorReplaceSearchEmpty),
        "naming.remove_text_empty" =>
            _strings.Get(UiTextKey.NamingErrorRemoveTextEmpty),
        "naming.placeholder_unknown" =>
            _strings.Get(UiTextKey.NamingErrorPlaceholderUnknown),
        "library.batch.no_changes" =>
            _strings.Get(UiTextKey.LibraryBatchDialogNoChanges),
        _ => _strings.Get(UiTextKey.LibraryBatchDialogIncomplete)
    };

    public Task ApplyDraftAsync(CancellationToken cancellationToken) =>
        ApplyAsync(cancellationToken);

    public void ReportInputError(string message)
    {
        StatusMessage = string.IsNullOrWhiteSpace(message)
            ? _strings.Get(UiTextKey.BatchMetadataInputInvalid)
            : message;
        HasFocusedProblem = true;
    }

    partial void OnIsSubmittingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApply));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        if (!TryBuildDraft(out LibraryBatchEditDraft? draft, out string? error))
        {
            StatusMessage = error
                ?? _strings.Get(UiTextKey.LibraryBatchDialogCannotApply);
            HasFocusedProblem = true;
            return;
        }

        IsSubmitting = true;
        HasFocusedProblem = false;
        try
        {
            LibraryBatchApplyResult result;
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                result = await _editorService.ApplyAsync(
                    _selection,
                    draft!,
                    cancellationToken);
            }

            LastResult = result;
            if (result.Succeeded)
            {
                StatusMessage =
                    string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.LibraryBatchDialogUpdatedFormat),
                        result.ChangedCount,
                        result.UnchangedCount);
                return;
            }

            StatusMessage = ErrorMessage(result.ErrorCode);
            HasFocusedProblem = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.LibraryBatchDialogCancelled);
        }
        catch (Exception)
        {
            StatusMessage = ErrorMessage("library.batch.persistence_failed");
            HasFocusedProblem = true;
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    private bool TryBuildDraft(
        out LibraryBatchEditDraft? draft,
        out string? error)
    {
        if (!Metadata.TryBuildDraft(
                out BatchMetadataDraft? metadata,
                out error))
        {
            draft = null;
            return false;
        }

        if (!Naming.TryBuildDefinition(
                out NamingDefinition? naming,
                out string? namingError))
        {
            draft = null;
            error = ErrorMessage(namingError);
            return false;
        }

        if (metadata is null && naming is null)
        {
            draft = null;
            error = ErrorMessage("library.batch.no_changes");
            return false;
        }

        Naming.RefreshPreview();
        if (Naming.LastPreview?.CanApply != true)
        {
            draft = null;
            error = ErrorMessage(
                Naming.FirstErrorCode ?? Naming.LastPreview?.ErrorCode);
            return false;
        }

        draft = LibraryBatchEditDraft.Create(
            metadata,
            naming,
            Metadata.ExistingTermSnapshotsFor(metadata));
        error = null;
        return true;
    }

    private BatchMetadataDraft? MetadataDraftOrNull()
    {
        Metadata.TryBuildDraft(out BatchMetadataDraft? draft, out _);
        return draft;
    }

    private void OnDraftChanged(object? sender, EventArgs e)
    {
        Naming.RefreshPreview();
        RefreshCoordinatorState();
    }

    private void OnPreviewChanged(object? sender, EventArgs e) =>
        RefreshCoordinatorState();

    private void RefreshCoordinatorState()
    {
        string? issueCode = Naming.FirstErrorCode;
        if (issueCode is not null)
        {
            StatusMessage = ErrorMessage(issueCode);
        }
        else if (!HasFocusedProblem)
        {
            StatusMessage = string.Empty;
        }

        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(PreviewRows));
        ApplyCommand.NotifyCanExecuteChanged();
    }
}
