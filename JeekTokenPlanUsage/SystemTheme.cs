using Avalonia;
using Avalonia.Styling;
using Microsoft.Win32;

namespace JeekTokenPlanUsage;

/// Reads the current Windows light/dark setting straight from the registry and
/// drives Avalonia's RequestedThemeVariant so all windows and popups update
/// live when the user switches theme or when Windows broadcasts a theme change.
internal static class SystemTheme
{
    private const string PersonalizeKey =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static string _configuredTheme = "system";

    public static string ConfiguredTheme => _configuredTheme;

    public static bool IsDarkTheme => _configuredTheme switch
    {
        "dark" => true,
        "light" => false,
        _ => AppsDark,
    };

    public static void Apply(string theme)
    {
        _configuredTheme = AppSettings.NormalizeTheme(theme);
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = _configuredTheme switch
            {
                "dark" => ThemeVariant.Dark,
                "light" => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
        }
    }

    /// Dark mode for app windows, menus and popups (AppsUseLightTheme == 0).
    public static bool AppsDark => Read("AppsUseLightTheme");

    /// Dark mode for the taskbar / system surfaces (SystemUsesLightTheme == 0).
    public static bool TaskbarDark => Read("SystemUsesLightTheme");

    private static bool Read(string valueName)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            if (key?.GetValue(valueName) is int v)
                return v == 0;
        }
        catch { }
        return true; // assume dark when the value is unavailable
    }
}
