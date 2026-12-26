using System;
using System.IO;
using System.Text.Json;

namespace PPS.App.Services;

public static class AppUpdateSettingsStore
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PPS");

    private static readonly string SettingsPath =
        Path.Combine(SettingsDirectory, "updater-settings.json");

    private sealed record SettingsDocument
    {
        public bool CheckForUpdatesAutomatically { get; init; } = true;
    }

    public static bool LoadAutomaticChecksEnabled()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return true;
            var settings = JsonSerializer.Deserialize<SettingsDocument>(File.ReadAllText(SettingsPath));
            return settings?.CheckForUpdatesAutomatically ?? true;
        }
        catch
        {
            return true;
        }
    }

    public static void SaveAutomaticChecksEnabled(bool enabled)
    {
        Directory.CreateDirectory(SettingsDirectory);
        var temporaryPath = SettingsPath + ".tmp";
        var json = JsonSerializer.Serialize(new SettingsDocument
        {
            CheckForUpdatesAutomatically = enabled
        });

        try
        {
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
