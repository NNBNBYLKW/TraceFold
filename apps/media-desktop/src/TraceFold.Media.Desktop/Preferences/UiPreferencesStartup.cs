using System.Globalization;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Infrastructure.Paths;

namespace TraceFold.Media.Desktop.Preferences;

public sealed record UiPreferencesStartupState(
    AppDataPaths Paths,
    UiPreferencesRuntime Runtime);

public static class UiPreferencesStartup
{
    public static UiPreferencesStartupState Load() =>
        Load(new LocalAppDataPathProvider().GetPaths());

    public static UiPreferencesStartupState Load(AppDataPaths paths) =>
        Load(paths, UiLanguagePolicy.ApplyToProcess);

    internal static UiPreferencesStartupState LoadInMemory(
        AppDataPaths paths) =>
        LoadInMemory(paths, UiLanguagePolicy.ApplyToProcess);

    public static UiPreferencesStartupState Load(
        AppDataPaths paths,
        Action<string> applyResourceLanguage)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(applyResourceLanguage);
        var runtime = new UiPreferencesRuntime(
            new FileUiPreferencesStore(paths));
        runtime.LoadAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        ApplyResourceLanguage(runtime, applyResourceLanguage);
        return new UiPreferencesStartupState(paths, runtime);
    }

    internal static UiPreferencesStartupState LoadInMemory(
        AppDataPaths paths,
        Action<string> applyResourceLanguage)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(applyResourceLanguage);
        var runtime = new UiPreferencesRuntime(
            new SessionUiPreferencesStore(paths));
        runtime.LoadAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        ApplyResourceLanguage(runtime, applyResourceLanguage);
        return new UiPreferencesStartupState(paths, runtime);
    }

    private static void ApplyResourceLanguage(
        UiPreferencesRuntime runtime,
        Action<string> applyResourceLanguage)
    {
        string resourceLanguage = UiLanguagePolicy.ResolveResourceLanguage(
            runtime.Current.Language,
            CultureInfo.CurrentUICulture);
        try
        {
            applyResourceLanguage(resourceLanguage);
        }
        catch
        {
            try
            {
                applyResourceLanguage(
                    UiLanguagePolicy.EnglishResourceLanguage);
            }
            catch
            {
            }
        }
    }
}

internal sealed class SessionUiPreferencesStore : IUiPreferencesStore
{
    private readonly TimeProvider _timeProvider;
    private UiPreferencesDocument _current;

    internal SessionUiPreferencesStore(
        AppDataPaths paths,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _timeProvider = timeProvider ?? TimeProvider.System;
        FilePath = Path.Combine(
            paths.RootDirectory,
            UiPreferencesContract.RelativeFileName);
        _current = CreateDefault();
    }

    public string FilePath { get; }

    public Task<UiPreferencesLoadResult> LoadAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new UiPreferencesLoadResult(
            _current,
            UiPreferencesLoadState.Missing,
            null,
            "ui_preferences.session_only"));
    }

    public Task<UiPreferencesSaveResult> SaveAsync(
        UiPreferencesDocument document,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        _current = document;
        return Task.FromResult(new UiPreferencesSaveResult(
            Persisted: false,
            ErrorCode: "ui_preferences.session_only"));
    }

    private UiPreferencesDocument CreateDefault() =>
        new(
            UiPreferencesSchema.Version,
            UiPreferencesLanguage.System,
            UiPreferencesAppearance.System,
            _timeProvider.GetUtcNow());
}
