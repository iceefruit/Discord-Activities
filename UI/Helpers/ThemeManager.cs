using System.Windows;

namespace Presence.UI;

public static class ThemeManager
{
    private const string DarkThemePath = "/Presence;component/UI/Themes/DarkTheme.xaml";
    private const string LightThemePath = "/Presence;component/UI/Themes/LightTheme.xaml";

    public static bool IsDark { get; private set; } = true;

    public static event Action<bool>? ThemeChanged;

    public static void ApplyTheme(bool isDark)
    {
        IsDark = isDark;

        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            var src = merged[i].Source?.OriginalString;
            if (src is not null &&
                (src.EndsWith("UI/Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith("UI/Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                merged.RemoveAt(i);
            }
        }

        var targetUri = new Uri(isDark ? DarkThemePath : LightThemePath, UriKind.Relative);
        merged.Insert(0, new ResourceDictionary { Source = targetUri });
        ThemeChanged?.Invoke(isDark);
    }
}
