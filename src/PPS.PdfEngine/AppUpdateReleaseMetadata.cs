using System;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PPS.PdfEngine;

public sealed class AppSemanticVersion : IComparable<AppSemanticVersion>, IEquatable<AppSemanticVersion>
{
    private static readonly Regex Pattern = new(
        @"^(?:v)?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string[] _preRelease;

    private AppSemanticVersion(int major, int minor, int patch, string[] preRelease)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        _preRelease = preRelease;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    public static AppSemanticVersion FromAssemblyVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new AppSemanticVersion(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build),
            []);
    }

    public static bool TryParse(string? value, out AppSemanticVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var match = Pattern.Match(value.Trim());
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var major) ||
            !int.TryParse(match.Groups[2].Value, out var minor) ||
            !int.TryParse(match.Groups[3].Value, out var patch))
        {
            return false;
        }

        var preRelease = match.Groups[4].Success
            ? match.Groups[4].Value.Split('.', StringSplitOptions.None)
            : [];

        if (preRelease.Any(identifier =>
                identifier.Length == 0 ||
                (identifier.All(char.IsDigit) && identifier.Length > 1 && identifier[0] == '0')))
        {
            return false;
        }

        version = new AppSemanticVersion(major, minor, patch, preRelease);
        return true;
    }

    public static AppSemanticVersion Parse(string value) =>
        TryParse(value, out var version)
            ? version!
            : throw new FormatException($"'{value}' is not a valid semantic version.");

    public int CompareTo(AppSemanticVersion? other)
    {
        if (other is null) return 1;

        var comparison = Major.CompareTo(other.Major);
        if (comparison != 0) return comparison;
        comparison = Minor.CompareTo(other.Minor);
        if (comparison != 0) return comparison;
        comparison = Patch.CompareTo(other.Patch);
        if (comparison != 0) return comparison;

        if (_preRelease.Length == 0 && other._preRelease.Length == 0) return 0;
        if (_preRelease.Length == 0) return 1;
        if (other._preRelease.Length == 0) return -1;

        var shared = Math.Min(_preRelease.Length, other._preRelease.Length);
        for (var index = 0; index < shared; index++)
        {
            var left = _preRelease[index];
            var right = other._preRelease[index];
            var leftNumeric = left.All(char.IsDigit);
            var rightNumeric = right.All(char.IsDigit);

            if (leftNumeric && rightNumeric)
                comparison = left.Length != right.Length
                    ? left.Length.CompareTo(right.Length)
                    : string.Compare(left, right, StringComparison.Ordinal);
            else if (leftNumeric != rightNumeric)
                comparison = leftNumeric ? -1 : 1;
            else
                comparison = string.Compare(left, right, StringComparison.Ordinal);

            if (comparison != 0) return comparison;
        }

        return _preRelease.Length.CompareTo(other._preRelease.Length);
    }

    public bool Equals(AppSemanticVersion? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is AppSemanticVersion other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join('.', _preRelease));
    public override string ToString() => $"{Major}.{Minor}.{Patch}" +
        (_preRelease.Length == 0 ? string.Empty : "-" + string.Join('.', _preRelease));

    public static bool operator >(AppSemanticVersion left, AppSemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(AppSemanticVersion left, AppSemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(AppSemanticVersion left, AppSemanticVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(AppSemanticVersion left, AppSemanticVersion right) => left.CompareTo(right) <= 0;
}

public sealed record AppUpdateAsset(string Name, string DownloadUrl)
{
    /// <summary>
    /// GitHub's release asset digest, when supplied in the release API response.
    /// The value is a lowercase 64-character SHA-256 hex string without the "sha256:" prefix.
    /// </summary>
    public string? Sha256 { get; init; }
}

public sealed record AppUpdateReleaseMetadata(
    string TagName,
    AppSemanticVersion Version,
    string ReleaseNotes,
    AppUpdateAsset InstallerAsset,
    AppUpdateAsset ChecksumAsset)
{
    public string? ExpectedSha256 { get; init; }
}

public static class AppUpdateReleaseParser
{
    // The end-user release repository is intentionally separate from the source repository.
    public const string LatestReleaseApiUrl =
        "https://api.github.com/repos/suitandsyntax/PPS/releases/latest";
    public const string LatestReleaseApiPath = "/repos/suitandsyntax/PPS/releases/latest";
    public const string ApiReleaseAssetPathPrefix = "/repos/suitandsyntax/PPS/releases/assets/";
    public const string BrowserReleaseAssetPathPrefix = "/suitandsyntax/PPS/releases/download/";
    public static AppUpdateReleaseMetadata ParseReleaseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var tagName = GetRequiredString(root, "tag_name");
        var version = AppSemanticVersion.Parse(tagName);
        var notes = GetOptionalString(root, "body") ?? string.Empty;

        if (!root.TryGetProperty("assets", out var assetsElement) ||
            assetsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The GitHub release does not contain an assets list.");

        var assets = assetsElement.EnumerateArray()
            .Select(element =>
            {
                var asset = new AppUpdateAsset(
                    GetRequiredString(element, "name"),
                    GetOptionalString(element, "url") ??
                        GetRequiredString(element, "browser_download_url"));

                return asset with
                {
                    Sha256 = ParseGitHubSha256Digest(GetOptionalString(element, "digest"))
                };
            })
            .ToArray();

        var installer = assets
            .Where(asset => asset.Name.StartsWith("PPS-Setup-", StringComparison.OrdinalIgnoreCase) &&
                            asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .OrderBy(asset => string.Equals(asset.Name, "PPS-Setup-x64.exe", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault()
            ?? throw new InvalidDataException("The GitHub release is missing its PPS Windows installer asset.");

        var checksum = assets
            .Where(asset => IsChecksumAsset(asset.Name))
            .OrderBy(asset => string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ? 0 :
                              string.Equals(asset.Name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .FirstOrDefault()
            ?? throw new InvalidDataException("The GitHub release is missing SHA256SUMS.txt or a .sha256 asset.");

        ValidateGitHubAssetUrl(installer.DownloadUrl, installer.Name);
        ValidateGitHubAssetUrl(checksum.DownloadUrl, checksum.Name);

        return new AppUpdateReleaseMetadata(tagName, version, notes, installer, checksum);
    }

    public static string ParseExpectedChecksum(
        string checksumContent,
        string installerFileName,
        string checksumAssetName)
    {
        if (string.IsNullOrWhiteSpace(checksumContent))
            throw new InvalidDataException("The published checksum file is empty.");

        var installerName = Path.GetFileName(installerFileName);
        var checksumName = Path.GetFileName(checksumAssetName);

        foreach (var rawLine in checksumContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(
                rawLine.Trim(),
                @"^(?<hash>[A-Fa-f0-9]{64})\s+(?:\*)?(?<file>.+?)\s*$",
                RegexOptions.CultureInvariant);

            if (!match.Success) continue;

            var candidateName = Path.GetFileName(match.Groups["file"].Value.Trim().Trim('"'));
            if (string.Equals(candidateName, installerName, StringComparison.OrdinalIgnoreCase))
                return match.Groups["hash"].Value.ToLowerInvariant();
        }

        var rawHash = Regex.Match(checksumContent.Trim(), @"^[A-Fa-f0-9]{64}$");
        if (rawHash.Success && checksumName.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
        {
            var associatedName = checksumName[..^".sha256".Length];
            if (string.Equals(associatedName, installerName, StringComparison.OrdinalIgnoreCase))
                return rawHash.Value.ToLowerInvariant();
        }

        throw new InvalidDataException($"The checksum asset does not contain an entry for '{installerName}'.");
    }

    public static string ComputeSha256(ReadOnlySpan<byte> content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    public static bool VerifySha256(ReadOnlySpan<byte> content, string expectedSha256)
    {
        if (!IsValidSha256(expectedSha256))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(content),
            Convert.FromHexString(expectedSha256));
    }

    public static bool IsValidSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static bool IsChecksumAsset(string name) =>
        string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase);

    private static string? ParseGitHubSha256Digest(string? digest)
    {
        const string prefix = "sha256:";

        if (string.IsNullOrWhiteSpace(digest) ||
            !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var hash = digest[prefix.Length..].Trim();
        return IsValidSha256(hash) ? hash.ToLowerInvariant() : null;
    }

    private static string GetRequiredString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(property.GetString()))
            throw new InvalidDataException($"The GitHub release response is missing '{propertyName}'.");

        return property.GetString()!;
    }

    private static string? GetOptionalString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static void ValidateGitHubAssetUrl(string url, string assetName)
    {
        var isValid = Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            (
                (string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) &&
                 uri.AbsolutePath.StartsWith(
                     ApiReleaseAssetPathPrefix,
                     StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
                 uri.AbsolutePath.StartsWith(
                     BrowserReleaseAssetPathPrefix,
                     StringComparison.OrdinalIgnoreCase))
            );

        if (!isValid)
            throw new InvalidDataException($"The GitHub release asset '{assetName}' has an unexpected download URL.");
    }
}
