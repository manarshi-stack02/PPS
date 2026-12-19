using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PPS.App.Terms;

/// <summary>
/// Loads the bundled EULA and records acceptance for the current Windows user.
/// Acceptance is kept separately from PPS workspace and preference data.
/// </summary>
public static class TermsAcceptanceService
{
    public const string CurrentTermsVersion = "1.0";
    public const string TermsFileName = "PPS_Terms_and_Conditions.txt";

    private static readonly string ConfigDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Personal PDF Studio");

    private static readonly string AcceptanceFilePath =
        Path.Combine(ConfigDirectory, "terms-acceptance.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static bool IsCurrentTermsVersionAccepted()
    {
        try
        {
            if (!File.Exists(AcceptanceFilePath))
                return false;

            var json = File.ReadAllText(AcceptanceFilePath, Encoding.UTF8);
            var record = JsonSerializer.Deserialize<TermsAcceptanceRecord>(json);

            return record is not null &&
                   string.Equals(
                       record.AcceptedTermsVersion,
                       CurrentTermsVersion,
                       StringComparison.Ordinal) &&
                   !string.IsNullOrWhiteSpace(record.AcceptedAt);
        }
        catch (Exception ex) when (
            ex is IOException ||
            ex is UnauthorizedAccessException ||
            ex is JsonException ||
            ex is NotSupportedException)
        {
            // Fail closed: invalid or unreadable acceptance data requires review.
            return false;
        }
    }

    public static void RecordCurrentTermsAcceptance()
    {
        Directory.CreateDirectory(ConfigDirectory);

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
    }

    public static string LoadTermsText()
    {
        var termsPath = Path.Combine(AppContext.BaseDirectory, TermsFileName);

        if (!File.Exists(termsPath))
        {
            throw new FileNotFoundException(
                "The PPS Terms file is missing. Restore " +
                $"{TermsFileName} beside the PPS executable.",
                termsPath);
        }

        var text = File.ReadAllText(termsPath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException($"The Terms file is empty: {termsPath}");

        return text;
    }

    private sealed class TermsAcceptanceRecord
    {
        [JsonPropertyName("acceptedTermsVersion")]
        public string AcceptedTermsVersion { get; init; } = string.Empty;

        [JsonPropertyName("acceptedAt")]
        public string AcceptedAt { get; init; } = string.Empty;
    }
}
