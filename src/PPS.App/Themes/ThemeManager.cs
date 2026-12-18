
using System;
using System.Linq;
using System.Windows;

namespace PPS.App.Themes;

public static class ThemeManager
{
    private const string LightThemeUri =
        "pack://application:,,,/PPS.App;component/Themes/Light.xaml";

    private const string DarkThemeUri =
        "pack://application:,,,/PPS.App;component/Themes/Dark.xaml";

    public static bool IsDark { get; private set; }

    public static void Toggle()
    {
        Apply(!IsDark);
    }

    public static void Apply(bool isDark)
    {
        var app = System.Windows.Application.Current;

        if (app == null)
            return;

        var dictionaries = app.Resources.MergedDictionaries;

        var existingDictionaries = dictionaries
            .Where(dictionary =>
                dictionary.Source != null &&
                (dictionary.Source.OriginalString.Contains("Light.xaml") ||
                 dictionary.Source.OriginalString.Contains("Dark.xaml")))
            .ToList();

        foreach (var dictionary in existingDictionaries)
        {
            dictionaries.Remove(dictionary);
        }

        var source = new Uri(
            isDark ? DarkThemeUri : LightThemeUri,
            UriKind.Absolute);

        dictionaries.Add(new ResourceDictionary
        {
            Source = source
        });

        IsDark = isDark;
    }
}
