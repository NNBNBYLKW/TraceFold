using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Preferences;

public sealed record UiPreferenceOption(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class UiPreferencesViewModel(
    UiPreferencesRuntime preferences,
    IUiStringProvider strings,
    IUiWriteGate? uiWrites = null) : ObservableObject
{
    private readonly IUiWriteGate? _uiWrites = uiWrites;

    public IReadOnlyList<UiPreferenceOption> LanguageOptions { get; } =
    [
        new(
            UiPreferencesLanguage.System,
            strings.Get(UiTextKey.LanguageSystem)),
        new(
            UiPreferencesLanguage.SimplifiedChinese,
            strings.Get(UiTextKey.LanguageChinese)),
        new(
            UiPreferencesLanguage.English,
            strings.Get(UiTextKey.LanguageEnglish))
    ];

    public IReadOnlyList<UiPreferenceOption> AppearanceOptions { get; } =
    [
        new(
            UiPreferencesAppearance.System,
            strings.Get(UiTextKey.AppearanceSystem)),
        new(
            UiPreferencesAppearance.Light,
            strings.Get(UiTextKey.AppearanceLight)),
        new(
            UiPreferencesAppearance.Dark,
            strings.Get(UiTextKey.AppearanceDark))
    ];

    [ObservableProperty]
    public partial UiPreferenceOption? SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial UiPreferenceOption? SelectedAppearance { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await preferences.LoadAsync(cancellationToken);
        SynchronizeSelections();
        StatusMessage = preferences.LoadState switch
        {
            UiPreferencesLoadState.Missing =>
                strings.Get(UiTextKey.MissingFallback),
            UiPreferencesLoadState.Invalid =>
                strings.Get(UiTextKey.InvalidFallback),
            UiPreferencesLoadState.Unreadable =>
                strings.Get(UiTextKey.UnreadableFallback),
            _ => string.Empty
        };
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (SelectedLanguage is null || SelectedAppearance is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await using IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken);
            UiPreferencesApplyResult result = await preferences.SaveAsync(
                SelectedLanguage.Value,
                SelectedAppearance.Value,
                cancellationToken);
            if (!result.SessionApplied)
            {
                StatusMessage = strings.Get(UiTextKey.SessionOnly);
                return;
            }

            StatusMessage = strings.Get(
                result.Persisted ? UiTextKey.Saved : UiTextKey.SessionOnly);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanSave() =>
        !IsBusy
        && SelectedLanguage is not null
        && SelectedAppearance is not null;

    private void SynchronizeSelections()
    {
        SelectedLanguage = LanguageOptions.First(
            option => StringComparer.Ordinal.Equals(
                option.Value,
                preferences.Current.Language));
        SelectedAppearance = AppearanceOptions.First(
            option => StringComparer.Ordinal.Equals(
                option.Value,
                preferences.Current.Appearance));
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        SaveCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedLanguageChanged(UiPreferenceOption? value)
    {
        _ = value;
        SaveCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedAppearanceChanged(UiPreferenceOption? value)
    {
        _ = value;
        SaveCommand.NotifyCanExecuteChanged();
    }
}
