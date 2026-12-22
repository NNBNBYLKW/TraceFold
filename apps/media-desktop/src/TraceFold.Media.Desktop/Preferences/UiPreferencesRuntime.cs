using TraceFold.Media.Application.Preferences;

namespace TraceFold.Media.Desktop.Preferences;

public sealed record UiPreferencesApplyResult(
    bool SessionApplied,
    bool Persisted,
    string? ErrorCode);

public sealed class UiPreferencesRuntime(
    IUiPreferencesStore store,
    TimeProvider? timeProvider = null)
{
    private readonly IUiPreferencesStore _store = store;
    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _loaded;

    public UiPreferencesDocument Current { get; private set; } =
        new(
            UiPreferencesSchema.Version,
            UiPreferencesLanguage.System,
            UiPreferencesAppearance.System,
            timeProvider?.GetUtcNow()
                ?? TimeProvider.System.GetUtcNow());

    public UiPreferencesLoadState LoadState { get; private set; } =
        UiPreferencesLoadState.Missing;

    public byte[]? InvalidOriginalBytes { get; private set; }

    public string? LastErrorCode { get; private set; }

    public event EventHandler? PreferencesChanged;

    public event Action<string>? AppearanceChanged;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded)
            {
                return;
            }

            string previousAppearance = Current.Appearance;
            UiPreferencesLoadResult result =
                await _store.LoadAsync(cancellationToken);
            Current = result.Preferences;
            LoadState = result.State;
            InvalidOriginalBytes = result.State == UiPreferencesLoadState.Invalid
                ? result.OriginalBytes
                : null;
            LastErrorCode = result.ErrorCode;
            _loaded = true;
            PreferencesChanged?.Invoke(this, EventArgs.Empty);
            if (!StringComparer.Ordinal.Equals(
                previousAppearance,
                Current.Appearance))
            {
                AppearanceChanged?.Invoke(Current.Appearance);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UiPreferencesApplyResult> SaveAsync(
        string language,
        string appearance,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            UiPreferencesReadingSettings? readingSettings =
                Current.ReadingSettings;
            int schemaVersion = readingSettings is null
                ? UiPreferencesSchema.Version
                : UiPreferencesSchema.ReadingSettingsVersion;
            var next = new UiPreferencesDocument(
                schemaVersion,
                language,
                appearance,
                _timeProvider.GetUtcNow(),
                readingSettings);
            return await SaveCurrentAsync(
                next,
                applyAppearance: true,
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UiPreferencesApplyResult> SaveReadingSettingsAsync(
        double fontSize,
        string colorScheme,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var next = new UiPreferencesDocument(
                UiPreferencesSchema.ReadingSettingsVersion,
                Current.Language,
                Current.Appearance,
                _timeProvider.GetUtcNow(),
                new UiPreferencesReadingSettings(fontSize, colorScheme));
            return await SaveCurrentAsync(
                next,
                applyAppearance: false,
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<UiPreferencesApplyResult> SaveCurrentAsync(
        UiPreferencesDocument next,
        bool applyAppearance,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> validation =
            UiPreferencesDocumentValidator.Validate(next);
        if (validation.Count != 0)
        {
            return new UiPreferencesApplyResult(
                false,
                false,
                string.Join(',', validation));
        }

        Current = next;
        _loaded = true;
        LastErrorCode = null;
        PreferencesChanged?.Invoke(this, EventArgs.Empty);
        if (applyAppearance)
        {
            AppearanceChanged?.Invoke(next.Appearance);
        }

        if (LoadState is UiPreferencesLoadState.Invalid
            or UiPreferencesLoadState.Unreadable)
        {
            LastErrorCode = "ui_preferences.overwrite_refused";
            return new UiPreferencesApplyResult(
                true,
                false,
                LastErrorCode);
        }

        UiPreferencesSaveResult save =
            await _store.SaveAsync(next, cancellationToken);
        LastErrorCode = save.ErrorCode;
        return new UiPreferencesApplyResult(
            true,
            save.Persisted,
            save.ErrorCode);
    }
}
