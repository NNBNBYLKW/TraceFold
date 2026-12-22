using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Preferences;

namespace TraceFold.Media.Desktop.Appearance;

public static class UiThemePolicy
{
    public static ElementTheme Resolve(string appearance) =>
        appearance switch
        {
            UiPreferencesAppearance.Light => ElementTheme.Light,
            UiPreferencesAppearance.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
}
