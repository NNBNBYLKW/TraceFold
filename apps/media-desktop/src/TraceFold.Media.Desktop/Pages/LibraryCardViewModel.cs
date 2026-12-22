using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed class LibraryCardViewModel : INotifyPropertyChanged
{
    private ImageSource? _thumbnailSource;
    private readonly IUiStringProvider _strings;

    public LibraryCardViewModel(
        LibraryAssetDto card,
        IUiStringProvider strings,
        ImageSource? thumbnailSource = null)
    {
        ArgumentNullException.ThrowIfNull(strings);
        Card = card;
        _strings = strings;
        _thumbnailSource = thumbnailSource;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public LibraryAssetDto Card { get; private set; }

    public Guid Id => Card.Id;

    public string AutomationId => $"LibraryCard_{Id:N}";

    public string DisplayName => Card.DisplayName;

    public string ActualFilename => Card.ActualFilename;

    public long MetadataVersion => Card.MetadataVersion;

    public MediaKind MediaKind => Card.MediaKind;

    public LibraryLifecycleState? LifecycleState => Card.LifecycleState;

    public long? LifecycleVersion => Card.LifecycleVersion;

    public bool? IsFavorite => Card.IsFavorite;

    public long? FavoriteVersion => Card.FavoriteVersion;

    public bool IsActiveLifecycle =>
        Card.LifecycleState is null or LibraryLifecycleState.Active;

    public bool CanToggleFavorite =>
        Card.LifecycleState == LibraryLifecycleState.Active
        && Card.LifecycleVersion is > 0
        && Card.IsFavorite is { } isFavorite
        && Card.FavoriteVersion is { } favoriteVersion
        && (isFavorite
            ? favoriteVersion > 0
            : favoriteVersion >= 0);

    public string FavoriteActionText => _strings.Get(
        !CanToggleFavorite
            ? UiTextKey.LibraryFavoriteUnavailableAction
            : IsFavorite == true
                ? UiTextKey.LibraryFavoriteRemove
                : UiTextKey.LibraryFavoriteAdd);

    public string FavoriteGlyph => IsFavorite == true
        ? "\uE735"
        : "\uE734";

    public bool CanRestore =>
        (Card.LifecycleState == LibraryLifecycleState.Archived
            || Card.LifecycleState == LibraryLifecycleState.Removed)
        && Card.LifecycleVersion is > 0;

    public string LifecycleStateText => _strings.Get(
        Card.LifecycleState switch
        {
            LibraryLifecycleState.Archived =>
                UiTextKey.LibraryLifecycleArchived,
            LibraryLifecycleState.Removed =>
                UiTextKey.LibraryLifecycleRemoved,
            LibraryLifecycleState.Active =>
                UiTextKey.LibraryLifecycleActive,
            _ => UiTextKey.LibraryLifecycleUnknown
        });

    public LibraryAssetAvailability Availability => IsActiveLifecycle
        ? Card.Availability ?? LibraryAssetAvailability.Available
        : LibraryAssetAvailability.Unknown;

    public string MediaKindText => _strings.Get(
        Card.MediaKind switch
        {
            MediaKind.Image => UiTextKey.LibraryMediaKindImage,
            MediaKind.Video => UiTextKey.LibraryMediaKindVideo,
            MediaKind.Comic => UiTextKey.LibraryMediaKindComic,
            MediaKind.Audio => UiTextKey.LibraryMediaKindAudio,
            MediaKind.Software => UiTextKey.LibraryMediaKindSoftware,
            MediaKind.EBook => UiTextKey.LibraryMediaKindEBook,
            _ => UiTextKey.LibraryMediaKindUnknown
        });

    public string AvailabilityText => IsActiveLifecycle
        ? Availability switch
        {
            LibraryAssetAvailability.Available =>
                _strings.Get(UiTextKey.LibraryAvailabilityAvailable),
            LibraryAssetAvailability.ConfirmedMissing =>
                _strings.Get(UiTextKey.LibraryAvailabilityConfirmedMissing),
            LibraryAssetAvailability.RootMissing =>
                _strings.Get(UiTextKey.LibraryAvailabilityRootMissing),
            LibraryAssetAvailability.VolumeNotReady =>
                _strings.Get(UiTextKey.LibraryAvailabilityVolumeNotReady),
            LibraryAssetAvailability.AccessDenied =>
                _strings.Get(UiTextKey.LibraryAvailabilityAccessDenied),
            LibraryAssetAvailability.IoUnavailable =>
                _strings.Get(UiTextKey.LibraryAvailabilityIoUnavailable),
            LibraryAssetAvailability.InvalidPath =>
                _strings.Get(UiTextKey.LibraryAvailabilityInvalidPath),
            _ => _strings.Get(UiTextKey.LibraryAvailabilityUnknown)
        }
        : LifecycleStateText;

    public bool IsAvailabilityWarning =>
        Availability != LibraryAssetAvailability.Available;

    public Visibility AvailabilityWarningVisibility => IsAvailabilityWarning
        ? Visibility.Visible
        : Visibility.Collapsed;

    /// <summary>
    /// Deterministic accessible name for the row. It carries only user-facing state and
    /// never a database identifier or an absolute path.
    /// </summary>
    public string AccessibleName
    {
        get
        {
            string name = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryCardAccessibleNameFormat),
                DisplayName,
                ActualFilename,
                MediaKindText);
            return IsAvailabilityWarning
                ? name + string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.LibraryCardAccessibleWarningFormat),
                    AvailabilityText)
                : name;
        }
    }

    public LibrarySelectionEntry SelectionEntry(int ordinal) =>
        new(Id, MetadataVersion, ordinal);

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

    /// <summary>
    /// Applies refreshed asset data and notifies exactly the projections that changed, so a
    /// row keeps its AutomationId while its accessible name follows the new state.
    /// </summary>
    public void Update(
        LibraryAssetDto card,
        ImageSource? thumbnailSource = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        string displayName = DisplayName;
        string actualFilename = ActualFilename;
        MediaKind mediaKind = MediaKind;
        LibraryLifecycleState? lifecycleState = LifecycleState;
        long? lifecycleVersion = LifecycleVersion;
        bool? isFavorite = IsFavorite;
        long? favoriteVersion = FavoriteVersion;
        bool canToggleFavorite = CanToggleFavorite;
        string favoriteActionText = FavoriteActionText;
        string favoriteGlyph = FavoriteGlyph;
        bool activeLifecycle = IsActiveLifecycle;
        bool canRestore = CanRestore;
        string lifecycleStateText = LifecycleStateText;
        string fallbackGlyph = FallbackGlyph;
        string mediaKindText = MediaKindText;
        LibraryAssetAvailability availability = Availability;
        string availabilityText = AvailabilityText;
        bool availabilityWarning = IsAvailabilityWarning;
        string accessibleName = AccessibleName;
        ImageSource? previousThumbnail = _thumbnailSource;

        Card = card;

        RaiseIfChanged(nameof(DisplayName), displayName, DisplayName);
        RaiseIfChanged(nameof(ActualFilename), actualFilename, ActualFilename);
        RaiseIfChanged(nameof(MediaKind), mediaKind, MediaKind);
        RaiseIfChanged(
            nameof(LifecycleState),
            lifecycleState,
            LifecycleState);
        RaiseIfChanged(
            nameof(LifecycleVersion),
            lifecycleVersion,
            LifecycleVersion);
        RaiseIfChanged(
            nameof(IsFavorite),
            isFavorite,
            IsFavorite);
        RaiseIfChanged(
            nameof(FavoriteVersion),
            favoriteVersion,
            FavoriteVersion);
        RaiseIfChanged(
            nameof(CanToggleFavorite),
            canToggleFavorite,
            CanToggleFavorite);
        RaiseIfChanged(
            nameof(FavoriteActionText),
            favoriteActionText,
            FavoriteActionText);
        RaiseIfChanged(
            nameof(FavoriteGlyph),
            favoriteGlyph,
            FavoriteGlyph);
        RaiseIfChanged(
            nameof(IsActiveLifecycle),
            activeLifecycle,
            IsActiveLifecycle);
        RaiseIfChanged(nameof(CanRestore), canRestore, CanRestore);
        RaiseIfChanged(
            nameof(LifecycleStateText),
            lifecycleStateText,
            LifecycleStateText);
        RaiseIfChanged(nameof(FallbackGlyph), fallbackGlyph, FallbackGlyph);
        RaiseIfChanged(nameof(MediaKindText), mediaKindText, MediaKindText);
        if (availability != Availability)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Availability)));
        }

        RaiseIfChanged(nameof(AvailabilityText), availabilityText, AvailabilityText);
        if (availabilityWarning != IsAvailabilityWarning)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(IsAvailabilityWarning)));
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(AvailabilityWarningVisibility)));
        }

        RaiseIfChanged(nameof(AccessibleName), accessibleName, AccessibleName);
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
}
