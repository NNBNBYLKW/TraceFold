using CommunityToolkit.Mvvm.ComponentModel;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed partial class ConflictDialogViewModel : ObservableObject
{
    public ConflictDialogViewModel(
        ConflictCaseDto conflict,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        ArgumentNullException.ThrowIfNull(strings);
        Case = conflict;
        Incoming = new ConflictMediaViewModel(conflict.Incoming, strings);
        Matches = conflict.Matches
            .Select(match => new ConflictMediaViewModel(match, strings))
            .ToArray();
        Guid? selectedId = conflict.PersistedSelectedMatchId
            ?? conflict.DefaultReplaceMatchId;
        SelectedMatch = selectedId is null
            ? null
            : Matches.FirstOrDefault(match => match.Id == selectedId.Value);
    }

    public ConflictCaseDto Case { get; }

    public ConflictMediaViewModel Incoming { get; }

    public IReadOnlyList<ConflictMediaViewModel> Matches { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReplace))]
    public partial ConflictMediaViewModel? SelectedMatch { get; set; }

    public bool CanReplace => Case.CanReplace && SelectedMatch is not null;
}

public sealed class ConflictMediaViewModel
{
    private readonly IUiStringProvider _strings;

    public ConflictMediaViewModel(
        ConflictMediaDto media,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(strings);
        Media = media;
        _strings = strings;
    }

    public ConflictMediaDto Media { get; }

    public Guid Id => Media.Id;

    public string DisplayName => Media.DisplayName;

    public string ActualFilename => Media.ActualFilename;

    public PreviewDescriptor? Preview => Media.Preview;

    public string RegistrationText => Media.IsIncoming
        ? _strings.Get(UiTextKey.ConflictRegistrationIncoming)
        : Media.IsRegistered
            ? _strings.Get(UiTextKey.ConflictRegistrationRegistered)
            : _strings.Get(UiTextKey.ConflictRegistrationUnregistered);

    public string ReasonText => Media.IsIncoming
        ? _strings.Get(UiTextKey.ConflictReasonNew)
        : FormatReasons(Media.Reason);

    public string SizeText => FormatSize(Media.Size);

    public string ModifiedText => Media.LastWriteTimeUtc
        .ToLocalTime()
        .ToString("yyyy-MM-dd HH:mm:ss");

    public string TechnicalText
    {
        get
        {
            var values = new List<string> { Media.Technical.Format.ToUpperInvariant() };
            if (Media.Technical.PixelWidth is int width
                && Media.Technical.PixelHeight is int height)
            {
                values.Add($"{width} × {height}");
            }

            if (Media.Technical.Duration is TimeSpan duration)
            {
                values.Add(duration.ToString(duration.TotalHours >= 1
                    ? @"h\:mm\:ss"
                    : @"m\:ss"));
            }

            return string.Join(" · ", values);
        }
    }

    public string AuthorsText => JoinOrEmpty(Media.Metadata.Authors);

    public string SeriesText => string.IsNullOrWhiteSpace(Media.Metadata.Series)
        ? _strings.Get(UiTextKey.ConflictValueUnset)
        : Media.Metadata.Series;

    public string TagsText => JoinOrEmpty(Media.Metadata.Tags);

    private string FormatReasons(ConflictReason reason)
    {
        var values = new List<string>();
        if (reason.HasFlag(ConflictReason.Name))
        {
            values.Add(_strings.Get(UiTextKey.ConflictReasonName));
        }

        if (reason.HasFlag(ConflictReason.Content))
        {
            values.Add(_strings.Get(UiTextKey.ConflictReasonContent));
        }

        return values.Count == 0
            ? _strings.Get(UiTextKey.ConflictReasonConfirm)
            : string.Join(_strings.Get(UiTextKey.CommonListSeparator), values);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{value:0} {units[unit]}"
            : $"{value:0.##} {units[unit]}";
    }

    private string JoinOrEmpty(IReadOnlyList<string> values) =>
        values.Count == 0
            ? _strings.Get(UiTextKey.ConflictValueUnset)
            : string.Join(_strings.Get(UiTextKey.CommonListSeparator), values);
}
