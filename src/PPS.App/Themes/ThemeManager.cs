using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace PPS.App.Themes;

public static class ThemeManager
{
    private const string LightThemeUri =
        "pack://application:,,,/PPS.App;component/Themes/Light.xaml";

    private const string DarkThemeUri =
        "pack://application:,,,/PPS.App;component/Themes/Dark.xaml";

    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS");

    private static readonly string SettingsPath =
        Path.Combine(SettingsDirectory, "settings.json");

    public static bool IsDark { get; private set; }

    /// <summary>
    /// Loads the user's saved appearance preference before the main window opens.
    /// Light mode is used when no preference has been saved.
    /// </summary>
    public static void Initialize()
    {
        var useDark = false;

        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppearanceSettings>(json);
                useDark = settings?.DarkMode ?? false;
            }
        }
        catch
        {
            // A damaged preference file must not prevent PPS from starting.
            useDark = false;
        }

        ApplyThemeResources(useDark);
    }

    public static void Toggle()
    {
        Apply(!IsDark);
    }

    public static void Apply(bool isDark)
    {
        ApplyThemeResources(isDark);
        SavePreference(isDark);
    }

    private static void ApplyThemeResources(bool isDark)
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
            dictionaries.Remove(dictionary);

        var source = new Uri(
            isDark ? DarkThemeUri : LightThemeUri,
            UriKind.Absolute);

        dictionaries.Add(new ResourceDictionary
        {
            Source = source
        });

        IsDark = isDark;
    }

    private static void SavePreference(bool isDark)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);

            var temporaryPath = SettingsPath + ".tmp";
            var json = JsonSerializer.Serialize(new AppearanceSettings
            {
                DarkMode = isDark
            });

            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        catch
        {
            // Theme changes should still apply even if the preference cannot be saved.
        }
    }

    private sealed class AppearanceSettings
    {
        public bool DarkMode { get; set; }
    }
}
