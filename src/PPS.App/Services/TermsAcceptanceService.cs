using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PPS.App.Services;

/// <summary>
/// Loads the bundled EULA and stores the version explicitly accepted by this Windows user.
/// Keep CurrentTermsVersion aligned with the EULA document version and Inno Setup TermsVersion.
/// </summary>
public static class TermsAcceptanceService
{
    public const string CurrentTermsVersion = "1.0";
    public const string TermsFileName = "PPS_Terms_and_Conditions.txt";

    private static readonly string UserDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS");

    private static readonly string AcceptanceFilePath =
        Path.Combine(UserDataDirectory, "terms-acceptance.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static string TermsFilePath =>
        Path.Combine(AppContext.BaseDirectory, TermsFileName);

    public static bool HasAcceptedCurrentVersion()
    {
        try
        {
            if (!File.Exists(AcceptanceFilePath))
                return false;

            var json = File.ReadAllText(AcceptanceFilePath, Encoding.UTF8);
            var record = JsonSerializer.Deserialize<TermsAcceptanceRecord>(json, JsonOptions);

            return record != null &&
                   string.Equals(record.AcceptedTermsVersion, CurrentTermsVersion, StringComparison.Ordinal) &&
                   !string.IsNullOrWhiteSpace(record.AcceptedAt);
        }
        catch
        {
            // A missing, malformed, or inaccessible record must never count as acceptance.
            return false;
        }
    }

    public static string LoadTermsText()
    {
        if (!File.Exists(TermsFilePath))
            throw new FileNotFoundException(
                $"The required {TermsFileName} file was not found beside PPS.App.exe.",
                TermsFilePath);

        var text = File.ReadAllText(TermsFilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException($"{TermsFileName} is empty.");

        return text;
    }

    public static bool TryRecordAcceptance(out string? error)
    {
        try
        {
            Directory.CreateDirectory(UserDataDirectory);

            var record = new TermsAcceptanceRecord
            {
                AcceptedTermsVersion = CurrentTermsVersion,
                AcceptedAt = DateTimeOffset.UtcNow.ToString("O")
            };

            var json = JsonSerializer.Serialize(record, JsonOptions);
            var temporaryPath = AcceptanceFilePath + ".tmp";

            File.WriteAllText(
                temporaryPath,
                json,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            File.Move(temporaryPath, AcceptanceFilePath, overwrite: true);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = $"PPS could not save your Terms acceptance record. Check write access to your local PPS user-data folder and try again.\n\n{ex.Message}";
            return false;
        }
    }

    private sealed class TermsAcceptanceRecord
    {
        public string AcceptedTermsVersion { get; set; } = string.Empty;
        public string AcceptedAt { get; set; } = string.Empty;
    }
}
