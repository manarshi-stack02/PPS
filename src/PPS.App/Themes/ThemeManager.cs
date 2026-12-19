using System;
using System.Collections.Generic;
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

    private static readonly Dictionary<string, int> LastPages =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool IsDark { get; private set; }

    public static int DefaultZoomPercent { get; private set; } = 100;
    public static bool RememberLastPage { get; private set; } = false;
    public static bool IncludeAnnotationsInPrint { get; private set; } = true;
    public static bool FitToPageOnPrint { get; private set; } = true;
    public static bool ConfirmBeforeOverwrite { get; private set; } = true;
    public static int RecentDocumentsLimit { get; private set; } = 30;

    /// <summary>
    /// Loads the user's appearance and PDF-reader preferences before the main window opens.
    /// </summary>
    public static void Initialize()
    {
        AppearanceSettings? settings = null;

        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                settings = JsonSerializer.Deserialize<AppearanceSettings>(json);
            }
        }
        catch
        {
            // A damaged preference file must not prevent PPS from starting.
        }

        IsDark = settings?.DarkMode ?? false;
        DefaultZoomPercent = ClampZoom(settings?.DefaultZoomPercent ?? 100);
        RememberLastPage = settings?.RememberLastPage ?? false;
        IncludeAnnotationsInPrint = settings?.IncludeAnnotationsInPrint ?? true;
        FitToPageOnPrint = settings?.FitToPageOnPrint ?? true;
        ConfirmBeforeOverwrite = settings?.ConfirmBeforeOverwrite ?? true;
        RecentDocumentsLimit = ClampRecentLimit(settings?.RecentDocumentsLimit ?? 30);

        LastPages.Clear();
        if (settings?.LastPages != null)
        {
            foreach (var entry in settings.LastPages)
            {
                if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value > 0)
                    LastPages[NormalizeDocumentPath(entry.Key)] = entry.Value;
            }
        }

        ApplyThemeResources(IsDark);
    }

    public static void Toggle() => Apply(!IsDark);

    public static void Apply(bool isDark)
    {
        ApplyThemeResources(isDark);
        IsDark = isDark;
        SavePreferences();
    }

    public static void SetDefaultZoomPercent(int value)
    {
        DefaultZoomPercent = ClampZoom(value);
        SavePreferences();
    }

    public static void SetRememberLastPage(bool value)
    {
        RememberLastPage = value;
        SavePreferences();
    }

    public static void SetIncludeAnnotationsInPrint(bool value)
    {
        IncludeAnnotationsInPrint = value;
        SavePreferences();
    }

    public static void SetFitToPageOnPrint(bool value)
    {
        FitToPageOnPrint = value;
        SavePreferences();
    }

    public static void SetConfirmBeforeOverwrite(bool value)
    {
        ConfirmBeforeOverwrite = value;
        SavePreferences();
    }

    public static void SetRecentDocumentsLimit(int value)
    {
        RecentDocumentsLimit = ClampRecentLimit(value);
        SavePreferences();
    }

    public static int GetLastPage(string filePath)
    {
        if (!RememberLastPage || string.IsNullOrWhiteSpace(filePath))
            return 1;

        return LastPages.TryGetValue(NormalizeDocumentPath(filePath), out var page)
            ? Math.Max(1, page)
            : 1;
    }

    public static void RecordLastPage(string filePath, int pageNumber)
    {
        if (!RememberLastPage || string.IsNullOrWhiteSpace(filePath) || pageNumber < 1)
            return;

        LastPages[NormalizeDocumentPath(filePath)] = pageNumber;
        SavePreferences();
    }

    private static int ClampZoom(int value) => Math.Clamp(value, 50, 300);

    private static int ClampRecentLimit(int value) =>
        value is 5 or 10 or 20 or 30 ? value : 30;

    private static string NormalizeDocumentPath(string filePath)
    {
        try
        {
            return Path.GetFullPath(filePath).ToUpperInvariant();
        }
        catch
        {
            return filePath.ToUpperInvariant();
        }
    }

    private static void ApplyThemeResources(bool isDark)
    {
        var app = System.Windows.Application.Current;
        if (app == null)
            return;

        var startupBackground = new System.Windows.Media.SolidColorBrush(
            isDark
                ? System.Windows.Media.Color.FromRgb(15, 27, 47)
                : System.Windows.Media.Color.FromRgb(248, 250, 252));
        startupBackground.Freeze();
        app.Resources["StartupWindowBackgroundBrush"] = startupBackground;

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
    }

    private static void SavePreferences()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);

            var temporaryPath = SettingsPath + ".tmp";
            var json = JsonSerializer.Serialize(new AppearanceSettings
            {
                DarkMode = IsDark,
                DefaultZoomPercent = DefaultZoomPercent,
                RememberLastPage = RememberLastPage,
                IncludeAnnotationsInPrint = IncludeAnnotationsInPrint,
                FitToPageOnPrint = FitToPageOnPrint,
                ConfirmBeforeOverwrite = ConfirmBeforeOverwrite,
                RecentDocumentsLimit = RecentDocumentsLimit,
                LastPages = new Dictionary<string, int>(LastPages, StringComparer.OrdinalIgnoreCase)
            }, new JsonSerializerOptions
            {
                WriteIndented = true
            });

            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        catch
        {
            // Preference saving must never interrupt PDF reading or editing.
        }
    }

    private sealed class AppearanceSettings
    {
        public bool DarkMode { get; set; }
        public int DefaultZoomPercent { get; set; } = 100;
        public bool RememberLastPage { get; set; } = false;
        public bool IncludeAnnotationsInPrint { get; set; } = true;
        public bool FitToPageOnPrint { get; set; } = true;
        public bool ConfirmBeforeOverwrite { get; set; } = true;
        public int RecentDocumentsLimit { get; set; } = 30;
        public Dictionary<string, int>? LastPages { get; set; }
    }
}
