using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed partial class LibraryMetadataDraftViewModel : ObservableObject
{
    private readonly IUiStringProvider _strings;

    public LibraryMetadataDraftViewModel(
        ITaxonomySearchService taxonomy,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(strings);
        _strings = strings;
        AddAuthorPicker = new(
            taxonomy, TaxonomyKind.Author, "LibraryBatchAddAuthor");
        AddTagPicker = new(
            taxonomy, TaxonomyKind.Tag, "LibraryBatchAddTag");
        RemoveAuthorPicker = new(
            taxonomy, TaxonomyKind.Author, "LibraryBatchRemoveAuthor");
        RemoveTagPicker = new(
            taxonomy, TaxonomyKind.Tag, "LibraryBatchRemoveTag");
        ReplaceAuthorPicker = new(
            taxonomy, TaxonomyKind.Author, "LibraryBatchReplaceAuthor");
        ReplaceSeriesPicker = new(
            taxonomy, TaxonomyKind.Series, "LibraryBatchReplaceSeries");
        ReplaceTagPicker = new(
            taxonomy, TaxonomyKind.Tag, "LibraryBatchReplaceTag");

        Observe(AddAuthorPicker);
        Observe(AddTagPicker);
        Observe(ReplaceAuthorPicker);
        Observe(ReplaceSeriesPicker);
        Observe(ReplaceTagPicker);
    }

    public event EventHandler? DraftChanged;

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

    public IReadOnlyList<TaxonomyTermDto> ExistingTermSnapshots
    {
        get
        {
            return TryBuildDraft(
                out BatchMetadataDraft? draft,
                out _)
                ? ExistingTermSnapshotsFor(draft)
                : [];
        }
    }

    public IReadOnlyList<TaxonomyTermDto> ExistingTermSnapshotsFor(
        BatchMetadataDraft? draft)
    {
        if (draft is null)
        {
            return [];
        }

        HashSet<(Guid Id, TaxonomyKind Kind)> referencedTerms =
            draft.Authors.Values
                .Concat(draft.Tags.Values)
                .Append(draft.Series.Value)
                .Where(reference => reference?.ExistingId is not null)
                .Select(reference => (
                    reference!.ExistingId!.Value,
                    reference.Kind))
                .ToHashSet();

        return AddAuthorPicker.SelectedChoices
            .Concat(AddTagPicker.SelectedChoices)
            .Concat(ReplaceAuthorPicker.SelectedChoices)
            .Concat(ReplaceSeriesPicker.SelectedChoices)
            .Concat(ReplaceTagPicker.SelectedChoices)
            .Select(choice => choice.ExistingTerm)
            .Where(term => term is not null)
            .Cast<TaxonomyTermDto>()
            .Concat(RemoveAuthors
                .Where(option => option.IsSelected)
                .Select(option => option.Coverage.Term))
            .Concat(RemoveTags
                .Where(option => option.IsSelected)
                .Select(option => option.Coverage.Term))
            .Where(term => referencedTerms.Contains((term.Id, term.Kind)))
            .DistinctBy(term => term.Id)
            .ToArray();
    }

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

    public bool ReplaceAuthorsInputEnabled =>
        ReplaceAuthorsEnabled && !ClearAuthors;

    public bool ReplaceSeriesInputEnabled =>
        ReplaceSeriesEnabled && !ClearSeries;

    public bool ReplaceTagsInputEnabled =>
        ReplaceTagsEnabled && !ClearTags;

    public void Load(LibraryBatchEditorDto editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (editor.Assets.Count == 0)
        {
            throw new ArgumentException(
                "The formal library editor cannot be empty.",
                nameof(editor));
        }

        SelectedCount = editor.Assets.Count;
        Mode = BatchMetadataMode.Add;
        ReplaceAuthorsEnabled = false;
        ClearAuthors = false;
        ReplaceSeriesEnabled = false;
        ClearSeries = false;
        ReplaceTagsEnabled = false;
        ClearTags = false;
        StatusMessage = string.Empty;

        AddAuthorPicker.ResetSelection();
        AddTagPicker.ResetSelection();
        ReplaceAuthorPicker.ResetSelection();
        ReplaceSeriesPicker.ResetSelection();
        ReplaceTagPicker.ResetSelection();

        UnobserveOptions(RemoveAuthorPicker.AvailableExisting);
        UnobserveOptions(RemoveTagPicker.AvailableExisting);
        RemoveAuthorPicker.SetAvailableExisting(editor.Authors.Select(
            coverage => new BatchTermCoverageOptionViewModel(
                coverage,
                editor.Assets.Count,
                "LibraryBatchRemoveAuthor")));
        RemoveTagPicker.SetAvailableExisting(editor.Tags.Select(
            coverage => new BatchTermCoverageOptionViewModel(
                coverage,
                editor.Assets.Count,
                "LibraryBatchRemoveTag")));
        ObserveOptions(RemoveAuthorPicker.AvailableExisting);
        ObserveOptions(RemoveTagPicker.AvailableExisting);
        OnPropertyChanged(nameof(RemoveAuthors));
        OnPropertyChanged(nameof(RemoveTags));
        RaiseDraftChanged();
    }

    public bool TryBuildDraft(
        out BatchMetadataDraft? draft,
        out string? error)
    {
        try
        {
            draft = Mode switch
            {
                BatchMetadataMode.Add => BuildAddDraft(),
                BatchMetadataMode.Remove => BuildRemoveDraft(),
                BatchMetadataMode.Replace => BuildReplaceDraft(),
                _ => throw new MetadataDraftValidationException(
                    _strings.Get(UiTextKey.BatchMetadataInvalidOperation))
            };
            error = null;
            StatusMessage = string.Empty;
            return true;
        }
        catch (MetadataDraftValidationException validation)
        {
            draft = null;
            error = validation.Message;
            StatusMessage = validation.Message;
            return false;
        }
        catch (ArgumentException)
        {
            draft = null;
            error = _strings.Get(UiTextKey.BatchMetadataInputInvalid);
            StatusMessage = error;
            return false;
        }
    }

    partial void OnModeChanged(BatchMetadataMode value) => RaiseDraftChanged();

    partial void OnReplaceAuthorsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ReplaceAuthorsInputEnabled));
        RaiseDraftChanged();
    }

    partial void OnClearAuthorsChanged(bool value)
    {
        OnPropertyChanged(nameof(ReplaceAuthorsInputEnabled));
        RaiseDraftChanged();
    }

    partial void OnReplaceSeriesEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ReplaceSeriesInputEnabled));
        RaiseDraftChanged();
    }

    partial void OnClearSeriesChanged(bool value)
    {
        OnPropertyChanged(nameof(ReplaceSeriesInputEnabled));
        RaiseDraftChanged();
    }

    partial void OnReplaceTagsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ReplaceTagsInputEnabled));
        RaiseDraftChanged();
    }

    partial void OnClearTagsChanged(bool value)
    {
        OnPropertyChanged(nameof(ReplaceTagsInputEnabled));
        RaiseDraftChanged();
    }

    private BatchMetadataDraft? BuildAddDraft()
    {
        BatchTaxonomyReference[] authors =
            PreviewableValues(AddAuthorPicker);
        BatchTaxonomyReference[] tags = PreviewableValues(AddTagPicker);
        if (authors.Length == 0 && tags.Length == 0)
        {
            return null;
        }

        return BatchMetadataDraft.Create(
            BatchMetadataMode.Add,
            SetEdit(BatchMetadataFieldOperation.Add, authors),
            BatchMetadataSeriesEdit.Unchanged,
            SetEdit(BatchMetadataFieldOperation.Add, tags));
    }

    private BatchMetadataDraft? BuildRemoveDraft()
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
            return null;
        }

        return BatchMetadataDraft.Create(
            BatchMetadataMode.Remove,
            SetEdit(BatchMetadataFieldOperation.Remove, authors),
            BatchMetadataSeriesEdit.Unchanged,
            SetEdit(BatchMetadataFieldOperation.Remove, tags));
    }

    private BatchMetadataDraft? BuildReplaceDraft()
    {
        if (!ReplaceAuthorsEnabled
            && !ReplaceSeriesEnabled
            && !ReplaceTagsEnabled)
        {
            return null;
        }

        return BatchMetadataDraft.Create(
            BatchMetadataMode.Replace,
            ReplaceSetEdit(
                ReplaceAuthorsEnabled,
                ClearAuthors,
                PreviewableValues(ReplaceAuthorPicker)),
            ReplaceSeriesEdit(),
            ReplaceSetEdit(
                ReplaceTagsEnabled,
                ClearTags,
                PreviewableValues(ReplaceTagPicker)));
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
            PreviewableValues(ReplaceSeriesPicker).SingleOrDefault();
        return selected is null
            ? throw new MetadataDraftValidationException(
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
            ? throw new MetadataDraftValidationException(
                _strings.Get(UiTextKey.BatchMetadataReplaceValueOrClear))
            : new(BatchMetadataFieldOperation.Replace, values.ToArray());
    }

    private static BatchMetadataSetEdit SetEdit(
        BatchMetadataFieldOperation operation,
        IReadOnlyList<BatchTaxonomyReference> values) =>
        values.Count == 0
            ? BatchMetadataSetEdit.Unchanged
            : new(operation, values);

    private static BatchTaxonomyReference[] PreviewableValues(
        BatchTaxonomyPickerViewModel picker) =>
        picker.SelectedChoices
            .Select(choice => choice.Value)
            .ToArray();

    private void Observe(BatchTaxonomyPickerViewModel picker) =>
        picker.SelectedChoices.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ExistingTermSnapshots));
            RaiseDraftChanged();
        };

    private void ObserveOptions(
        IEnumerable<BatchTermCoverageOptionViewModel> options)
    {
        foreach (BatchTermCoverageOptionViewModel option in options)
        {
            option.PropertyChanged += OnRemoveOptionChanged;
        }
    }

    private void UnobserveOptions(
        IEnumerable<BatchTermCoverageOptionViewModel> options)
    {
        foreach (BatchTermCoverageOptionViewModel option in options)
        {
            option.PropertyChanged -= OnRemoveOptionChanged;
        }
    }

    private void OnRemoveOptionChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BatchTermCoverageOptionViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(ExistingTermSnapshots));
            RaiseDraftChanged();
        }
    }

    private void RaiseDraftChanged() => DraftChanged?.Invoke(this, EventArgs.Empty);

    private sealed class MetadataDraftValidationException(string message)
        : InvalidOperationException(message);
}
