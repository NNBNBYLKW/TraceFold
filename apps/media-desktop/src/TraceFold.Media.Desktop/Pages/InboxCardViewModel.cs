using System.Globalization;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed class InboxCardViewModel : INotifyPropertyChanged
{
    private ImageSource? _thumbnailSource;
    private long _metadataVersion;
    private readonly IUiStringProvider _strings;

    public InboxCardViewModel(
        InboxCardDto card,
        IUiStringProvider strings,
        ImageSource? thumbnailSource = null)
    {
        ArgumentNullException.ThrowIfNull(strings);
        Card = card;
        _strings = strings;
        _metadataVersion = card.MetadataVersion;
        _thumbnailSource = thumbnailSource;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public InboxCardDto Card { get; private set; }

    public Guid Id => Card.Id;

    public long MetadataVersion => _metadataVersion;

    public InboxAction AllowedActions => Card.AllowedActions;

    public string AutomationId => $"InboxCard_{Id:N}";

    public string ActualFilename => Card.ActualFilename;

    public string DisplayName => Card.DisplayName;

    public string StatusText =>
        ProjectText().StatusText;

    /// <summary>
    /// Deterministic accessible name for the row. It carries the localized display name
    /// and status only: never a database identifier or an absolute path.
    /// </summary>
    public string AccessibleName => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.InboxCardAccessibleNameFormat),
        DisplayName,
        StatusText);

    public string ProgressText => ProjectText().ProgressText;

    public double ProcessingProgress => Card.Processing?.ProgressPercent ?? 0;

    public Visibility ProcessingVisibility => State is
        InboxItemState.ProcessingQueued or InboxItemState.Processing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public InboxItemState State => Card.State;

    public ImageSource? ThumbnailSource => _thumbnailSource;

    public Visibility ThumbnailVisibility => _thumbnailSource is null
        ? Visibility.Collapsed
        : Visibility.Visible;

    public Visibility FallbackVisibility => _thumbnailSource is null
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string FallbackGlyph => Card.MediaKind switch
    {
        MediaKind.Image => "\uEB9F",
        MediaKind.Comic => "\uE736",
        MediaKind.Audio => "\uE8D6",
        MediaKind.EBook => "\uE82D",
        _ => "\uE714"
    };

    public InboxSelectionEntry SelectionEntry(int ordinal) =>
        new(Id, MetadataVersion, ordinal);

    public void UpdateMetadataVersion(long version)
    {
        if (version < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }

        _metadataVersion = Math.Max(_metadataVersion, version);
    }

    /// <summary>
    /// Applies refreshed card data and notifies exactly the projections that changed, so a
    /// row keeps its AutomationId while its accessible name follows the new state.
    /// </summary>
    public void Update(
        InboxCardDto card,
        ImageSource? thumbnailSource = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        InboxItemState state = State;
        InboxAction allowedActions = AllowedActions;
        string fallbackGlyph = FallbackGlyph;
        string progressText = ProgressText;
        double processingProgress = ProcessingProgress;
        Visibility processingVisibility = ProcessingVisibility;
        string displayName = DisplayName;
        string status = StatusText;
        string actualFilename = ActualFilename;
        string accessibleName = AccessibleName;
        ImageSource? previousThumbnail = _thumbnailSource;

        Card = card;
        _metadataVersion = Math.Max(_metadataVersion, card.MetadataVersion);

        RaiseIfChanged(nameof(DisplayName), displayName, DisplayName);
        RaiseIfChanged(nameof(StatusText), status, StatusText);
        RaiseIfChanged(nameof(ActualFilename), actualFilename, ActualFilename);
        RaiseIfChanged(nameof(AccessibleName), accessibleName, AccessibleName);
        RaiseIfChanged(nameof(State), state, State);
        RaiseIfChanged(nameof(FallbackGlyph), fallbackGlyph, FallbackGlyph);
        RaiseIfChanged(nameof(AllowedActions), allowedActions, AllowedActions);
        RaiseIfChanged(nameof(ProgressText), progressText, ProgressText);
        RaiseIfChanged(
            nameof(ProcessingProgress),
            processingProgress,
            ProcessingProgress);
        RaiseIfChanged(
            nameof(ProcessingVisibility),
            processingVisibility,
            ProcessingVisibility);
        if (!ReferenceEquals(previousThumbnail, thumbnailSource))
        {
            _thumbnailSource = thumbnailSource;
            Raise(nameof(ThumbnailSource));
            Raise(nameof(ThumbnailVisibility));
            Raise(nameof(FallbackVisibility));
        }
    }

    public void ClearThumbnail()
    {
        if (_thumbnailSource is null)
            return;

        _thumbnailSource = null;
        Raise(nameof(ThumbnailSource));
        Raise(nameof(ThumbnailVisibility));
        Raise(nameof(FallbackVisibility));
    }

    private void RaiseIfChanged<T>(string propertyName, T before, T after)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after))
        {
            Raise(propertyName);
        }
    }

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private InboxStateTextProjection ProjectText()
    {
        ProcessingSummaryDto? processing = Card.Processing;
        return InboxStateTextPresenter.Project(
            Card.State,
            processing is null
                ? null
                : new InboxProcessingTextFacts(
                    processing.Status,
                    processing.StepKey,
                    processing.ProgressPercent),
            _strings);
    }
}
