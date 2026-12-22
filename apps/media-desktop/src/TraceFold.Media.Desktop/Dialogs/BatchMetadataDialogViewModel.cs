using CommunityToolkit.Mvvm.ComponentModel;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed partial class BatchTermCoverageOptionViewModel(
    BatchTermCoverageDto coverage,
    int totalSelected,
    string? automationScope = null) : ObservableObject
{
    public BatchTermCoverageDto Coverage { get; } = coverage;

    public int TotalSelected { get; } = totalSelected;

    public string DisplayText { get; } =
        $"{coverage.Term.DisplayName} · {coverage.SelectedCount}/{totalSelected}";

    public string SelectionAutomationId { get; } =
        $"{(string.IsNullOrWhiteSpace(automationScope)
            ? $"BatchMetadata{coverage.Term.Kind}"
            : automationScope.Trim())}-Select-{coverage.Term.Id:N}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed partial class BatchMetadataDialogViewModel : ObservableObject
{
    private readonly IUiStringProvider _strings;
    private IReadOnlyList<InboxSelectionEntry> _selection = [];

    public BatchMetadataDialogViewModel(
        ITaxonomySearchService taxonomy,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
        _strings = strings;
        AddAuthorPicker = new(
            taxonomy, TaxonomyKind.Author, "BatchMetadataAddAuthor");
        AddTagPicker = new(
            taxonomy, TaxonomyKind.Tag, "BatchMetadataAddTag");
        RemoveAuthorPicker = new(
            taxonomy, TaxonomyKind.Author, "BatchMetadataRemoveAuthor");
        RemoveTagPicker = new(
            taxonomy, TaxonomyKind.Tag, "BatchMetadataRemoveTag");
        ReplaceAuthorPicker = new(
            taxonomy, TaxonomyKind.Author, "BatchMetadataReplaceAuthor");
        ReplaceSeriesPicker = new(
            taxonomy, TaxonomyKind.Series, "BatchMetadataReplaceSeries");
        ReplaceTagPicker = new(
            taxonomy, TaxonomyKind.Tag, "BatchMetadataReplaceTag");
    }

    public BatchTaxonomyPickerViewModel AddAuthorPicker { get; }

    public BatchTaxonomyPickerViewModel AddTagPicker { get; }

    public BatchTaxonomyPickerViewModel RemoveAuthorPicker { get; }

    public BatchTaxonomyPickerViewModel RemoveTagPicker { get; }

    public BatchTaxonomyPickerViewModel ReplaceAuthorPicker { get; }

    public BatchTaxonomyPickerViewModel ReplaceSeriesPicker { get; }

    public BatchTaxonomyPickerViewModel ReplaceTagPicker { get; }

    public IReadOnlyList<BatchTermCoverageOptionViewModel> RemoveAuthors =>
        RemoveAuthorPicker.AvailableExisting;

    public IReadOnlyList<BatchTermCoverageOptionViewModel> RemoveTags =>
        RemoveTagPicker.AvailableExisting;

    [ObservableProperty]
    public partial BatchMetadataMode Mode { get; set; } = BatchMetadataMode.Add;

    [ObservableProperty]
    public partial int SelectedCount { get; private set; }

    [ObservableProperty]
    public partial bool ReplaceAuthorsEnabled { get; set; }

    [ObservableProperty]
    public partial bool ClearAuthors { get; set; }

    [ObservableProperty]
    public partial bool ReplaceSeriesEnabled { get; set; }

    [ObservableProperty]
    public partial bool ClearSeries { get; set; }

    [ObservableProperty]
    public partial bool ReplaceTagsEnabled { get; set; }

    [ObservableProperty]
    public partial bool ClearTags { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial BatchMetadataResult? LastResult { get; private set; }

    [ObservableProperty]
    public partial bool IsSubmitting { get; set; }

    public bool CanSubmit => !IsSubmitting;

    public bool ReplaceAuthorsInputEnabled =>
        ReplaceAuthorsEnabled && !ClearAuthors;

    public bool ReplaceSeriesInputEnabled =>
        ReplaceSeriesEnabled && !ClearSeries;

    public bool ReplaceTagsInputEnabled =>
        ReplaceTagsEnabled && !ClearTags;

    public void Load(
        BatchMetadataEditorDto editor,
        IReadOnlyList<InboxSelectionEntry> selection)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(selection);
        if (editor.SelectedCount != selection.Count)
        {
            throw new ArgumentException(
                "The editor summary does not match the selection snapshot.");
        }

        _selection = selection.ToArray();
        SelectedCount = editor.SelectedCount;
        Mode = BatchMetadataMode.Add;
        ReplaceAuthorsEnabled = false;
        ClearAuthors = false;
        ReplaceSeriesEnabled = false;
        ClearSeries = false;
        ReplaceTagsEnabled = false;
        ClearTags = false;
        StatusMessage = string.Empty;
        LastResult = null;

        AddAuthorPicker.ResetSelection();
        AddTagPicker.ResetSelection();
        ReplaceAuthorPicker.ResetSelection();
        ReplaceSeriesPicker.ResetSelection();
        ReplaceTagPicker.ResetSelection();
        RemoveAuthorPicker.SetAvailableExisting(editor.Authors.Select(
            coverage => new BatchTermCoverageOptionViewModel(
                coverage,
                editor.SelectedCount,
                "BatchMetadataRemoveAuthor")));
        RemoveTagPicker.SetAvailableExisting(editor.Tags.Select(
            coverage => new BatchTermCoverageOptionViewModel(
                coverage,
                editor.SelectedCount,
                "BatchMetadataRemoveTag")));
        OnPropertyChanged(nameof(RemoveAuthors));
        OnPropertyChanged(nameof(RemoveTags));
    }

    public bool TryBuildCommand(
        out BatchMetadataCommand? command,
        out string? error)
    {
        try
        {
            command = Mode switch
            {
                BatchMetadataMode.Add => BuildAddCommand(),
                BatchMetadataMode.Remove => BuildRemoveCommand(),
                BatchMetadataMode.Replace => BuildReplaceCommand(),
                _ => throw new BatchMetadataEditorValidationException(
                    _strings.Get(UiTextKey.BatchMetadataInvalidOperation))
            };
            error = null;
            StatusMessage = string.Empty;
            return true;
        }
        catch (BatchMetadataEditorValidationException validation)
        {
            command = null;
            error = validation.Message;
            StatusMessage = validation.Message;
            return false;
        }
        catch (ArgumentException)
        {
            command = null;
            error = _strings.Get(UiTextKey.BatchMetadataInputInvalid);
            StatusMessage = error;
            return false;
        }
    }

    public void ApplyResult(BatchMetadataResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        LastResult = result;
        StatusMessage = result.Succeeded
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.BatchMetadataUpdatedFormat),
                result.ChangedCount,
                result.UnchangedCount)
            : ResultError(result.ErrorCode);
    }

    public void ReportInputError(string message)
    {
        StatusMessage = string.IsNullOrWhiteSpace(message)
            ? _strings.Get(UiTextKey.BatchMetadataInputInvalid)
            : message;
    }

    partial void OnIsSubmittingChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(CanSubmit));
    }

    partial void OnReplaceAuthorsEnabledChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReplaceAuthorsInputEnabled));
    }

    partial void OnClearAuthorsChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReplaceAuthorsInputEnabled));
    }

    partial void OnReplaceSeriesEnabledChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReplaceSeriesInputEnabled));
    }

    partial void OnClearSeriesChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReplaceSeriesInputEnabled));
    }

    partial void OnReplaceTagsEnabledChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReplaceTagsInputEnabled));
    }

    partial void OnClearTagsChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReplaceTagsInputEnabled));
    }

    private BatchMetadataCommand BuildAddCommand()
    {
        BatchTaxonomyReference[] authors =
            AddAuthorPicker.SelectedValues.ToArray();
        BatchTaxonomyReference[] tags = AddTagPicker.SelectedValues.ToArray();
        if (authors.Length == 0 && tags.Length == 0)
        {
            throw new BatchMetadataEditorValidationException(
                _strings.Get(UiTextKey.BatchMetadataAddSelectionRequired));
        }

        return BatchMetadataCommand.Create(
            _selection,
            BatchMetadataMode.Add,
            SetEdit(BatchMetadataFieldOperation.Add, authors),
            BatchMetadataSeriesEdit.Unchanged,
            SetEdit(BatchMetadataFieldOperation.Add, tags));
    }

    private BatchMetadataCommand BuildRemoveCommand()
    {
        BatchTaxonomyReference[] authors = RemoveAuthors
            .Where(option => option.IsSelected)
            .Select(option => BatchTaxonomyReference.Existing(
                TaxonomyKind.Author,
                option.Coverage.Term.Id))
            .ToArray();
        BatchTaxonomyReference[] tags = RemoveTags
            .Where(option => option.IsSelected)
            .Select(option => BatchTaxonomyReference.Existing(
                TaxonomyKind.Tag,
                option.Coverage.Term.Id))
            .ToArray();
        if (authors.Length == 0 && tags.Length == 0)
        {
            throw new BatchMetadataEditorValidationException(
                _strings.Get(UiTextKey.BatchMetadataRemoveSelectionRequired));
        }

        return BatchMetadataCommand.Create(
            _selection,
            BatchMetadataMode.Remove,
            SetEdit(BatchMetadataFieldOperation.Remove, authors),
            BatchMetadataSeriesEdit.Unchanged,
            SetEdit(BatchMetadataFieldOperation.Remove, tags));
    }

    private BatchMetadataCommand BuildReplaceCommand()
    {
        if (!ReplaceAuthorsEnabled
            && !ReplaceSeriesEnabled
            && !ReplaceTagsEnabled)
        {
            throw new BatchMetadataEditorValidationException(
                _strings.Get(UiTextKey.BatchMetadataReplaceFieldRequired));
        }

        BatchMetadataSetEdit authors = ReplaceSetEdit(
            ReplaceAuthorsEnabled,
            ClearAuthors,
            ReplaceAuthorPicker.SelectedValues);
        BatchMetadataSeriesEdit series = ReplaceSeriesEdit();
        BatchMetadataSetEdit tags = ReplaceSetEdit(
            ReplaceTagsEnabled,
            ClearTags,
            ReplaceTagPicker.SelectedValues);
        return BatchMetadataCommand.Create(
            _selection,
            BatchMetadataMode.Replace,
            authors,
            series,
            tags);
    }

    private BatchMetadataSeriesEdit ReplaceSeriesEdit()
    {
        if (!ReplaceSeriesEnabled)
        {
            return BatchMetadataSeriesEdit.Unchanged;
        }

        if (ClearSeries)
        {
            return new(BatchMetadataFieldOperation.Clear, null);
        }

        BatchTaxonomyReference? selected =
            ReplaceSeriesPicker.SelectedValues.SingleOrDefault();
        return selected is null
            ? throw new BatchMetadataEditorValidationException(
                _strings.Get(UiTextKey.BatchMetadataReplaceValueOrClear))
            : new(BatchMetadataFieldOperation.Replace, selected);
    }

    private BatchMetadataSetEdit ReplaceSetEdit(
        bool enabled,
        bool clear,
        IReadOnlyList<BatchTaxonomyReference> values)
    {
        if (!enabled)
        {
            return BatchMetadataSetEdit.Unchanged;
        }

        if (clear)
        {
            return new(BatchMetadataFieldOperation.Clear, []);
        }

        return values.Count == 0
            ? throw new BatchMetadataEditorValidationException(
                _strings.Get(UiTextKey.BatchMetadataReplaceValueOrClear))
            : new(BatchMetadataFieldOperation.Replace, values.ToArray());
    }

    private static BatchMetadataSetEdit SetEdit(
        BatchMetadataFieldOperation operation,
        IReadOnlyList<BatchTaxonomyReference> values) =>
        values.Count == 0
            ? BatchMetadataSetEdit.Unchanged
            : new(operation, values);

    private string ResultError(string? errorCode) => errorCode switch
    {
        "batch.metadata.version_conflict" =>
            _strings.Get(UiTextKey.BatchMetadataVersionConflict),
        "batch.metadata.selection_changed" =>
            _strings.Get(UiTextKey.BatchMetadataSelectionChanged),
        _ => _strings.Get(UiTextKey.BatchMetadataIncomplete)
    };

    private sealed class BatchMetadataEditorValidationException(string message)
        : InvalidOperationException(message);
}
