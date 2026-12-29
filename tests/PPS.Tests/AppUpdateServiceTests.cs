using System;
using System.IO;
using System.Text;
using PPS.PdfEngine;

namespace PPS.Tests;

public sealed class AppUpdateServiceTests
{
    [Fact]
    public void LatestReleaseApiUrl_PointsToOfficialReleaseRepository()
    {
        Assert.Equal(
            "https://api.github.com/repos/suitandsyntax/PPS/releases/latest",
            AppUpdateReleaseParser.LatestReleaseApiUrl);
    }

    [Fact]
    public void SemanticVersion_UsesNumericComponents()
    {
        Assert.True(AppSemanticVersion.Parse("v1.10.0").CompareTo(AppSemanticVersion.Parse("1.9.9")) > 0);
        Assert.True(AppSemanticVersion.Parse("v2.0.0").CompareTo(AppSemanticVersion.Parse("1.99.99")) > 0);
    }

    [Fact]
    public void SemanticVersion_StableReleaseIsNewerThanPrerelease()
    {
        Assert.True(AppSemanticVersion.Parse("1.2.0").CompareTo(AppSemanticVersion.Parse("1.2.0-rc.3")) > 0);
        Assert.True(AppSemanticVersion.Parse("1.2.0-rc.3").CompareTo(AppSemanticVersion.Parse("1.2.0-rc.2")) > 0);
        Assert.True(AppSemanticVersion.Parse("1.2.0-rc.2").CompareTo(AppSemanticVersion.Parse("1.2.0-rc.10")) < 0);
    }

    [Fact]
    public void SemanticVersion_RejectsInvalidVersions()
    {
        Assert.False(AppSemanticVersion.TryParse("v01.2.0", out _));
        Assert.False(AppSemanticVersion.TryParse("release-1.2", out _));
    }

    [Fact]
    public void ParseReleaseJson_SelectsInstallerAndChecksumAssets()
    {
        const string json = """
        {
          "tag_name": "v1.2.0",
          "body": "Bug fixes and performance improvements.",
          "assets": [
            {
              "name": "PPS-Setup-x64.exe",
              "url": "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/101",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/PPS-Setup-x64.exe"
            },
            {
              "name": "SHA256SUMS.txt",
              "url": "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/102",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        var release = AppUpdateReleaseParser.ParseReleaseJson(json);
        Assert.Equal("v1.2.0", release.TagName);
        Assert.Equal("1.2.0", release.Version.ToString());
        Assert.Contains("Bug fixes", release.ReleaseNotes);
        Assert.Equal("PPS-Setup-x64.exe", release.InstallerAsset.Name);
        Assert.Equal("SHA256SUMS.txt", release.ChecksumAsset.Name);
        Assert.Equal(
            "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/101",
            release.InstallerAsset.DownloadUrl);
        Assert.Equal(
            "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/102",
            release.ChecksumAsset.DownloadUrl);
    }

    [Fact]
    public void ParseReleaseJson_RejectsUntrustedAssetUrls()
    {
        const string json = """
        {
          "tag_name": "v1.2.0",
          "body": "",
          "assets": [
            {
              "name": "PPS-Setup-x64.exe",
              "url": "https://example.invalid/PPS-Setup-x64.exe",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/PPS-Setup-x64.exe"
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        Assert.Throws<InvalidDataException>(() => AppUpdateReleaseParser.ParseReleaseJson(json));
    }

    [Fact]
    public void ParseReleaseJson_RejectsDevelopmentRepositoryAssetUrls()
    {
        const string json = """
        {
          "tag_name": "v1.2.0",
          "body": "",
          "assets": [
            {
              "name": "PPS-Setup-x64.exe",
              "url": "https://api.github.com/repos/manarshi-stack02/PPS/releases/assets/101",
              "browser_download_url": "https://github.com/manarshi-stack02/PPS/releases/download/v1.2.0/PPS-Setup-x64.exe"
            },
            {
              "name": "SHA256SUMS.txt",
              "url": "https://api.github.com/repos/manarshi-stack02/PPS/releases/assets/102",
              "browser_download_url": "https://github.com/manarshi-stack02/PPS/releases/download/v1.2.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        Assert.Throws<InvalidDataException>(() => AppUpdateReleaseParser.ParseReleaseJson(json));
    }

    [Fact]
    public void ParseReleaseJson_UsesGitHubProvidedInstallerSha256Digest()
    {
        const string expected = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var json = $$"""
        {
          "tag_name": "v1.2.0",
          "body": "Digest metadata test.",
          "assets": [
            {
              "name": "PPS-Setup-x64.exe",
              "url": "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/101",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/PPS-Setup-x64.exe",
              "digest": "sha256:{{expected}}"
            },
            {
              "name": "SHA256SUMS.txt",
              "url": "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/102",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        var release = AppUpdateReleaseParser.ParseReleaseJson(json);

        Assert.Equal(expected, release.InstallerAsset.Sha256);
        Assert.Null(release.ChecksumAsset.Sha256);
    }

    [Fact]
    public void ParseReleaseJson_IgnoresUnsupportedOrMalformedAssetDigest()
    {
        const string json = """
        {
          "tag_name": "v1.2.0",
          "body": "",
          "assets": [
            {
              "name": "PPS-Setup-x64.exe",
              "url": "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/101",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/PPS-Setup-x64.exe",
              "digest": "md5:1234"
            },
            {
              "name": "SHA256SUMS.txt",
              "url": "https://api.github.com/repos/suitandsyntax/PPS/releases/assets/102",
              "browser_download_url": "https://github.com/suitandsyntax/PPS/releases/download/v1.2.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        var release = AppUpdateReleaseParser.ParseReleaseJson(json);

        Assert.Null(release.InstallerAsset.Sha256);
    }

    [Fact]
    public void ParseExpectedChecksum_FindsInstallerEntryInSha256Sums()
    {
        const string expected = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var content = $"{expected}  PPS-Setup-x64.exe{Environment.NewLine}" +
                      "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff  other.zip";

        var checksum = AppUpdateReleaseParser.ParseExpectedChecksum(
            content, "PPS-Setup-x64.exe", "SHA256SUMS.txt");

        Assert.Equal(expected, checksum);
    }

    [Fact]
    public void ParseExpectedChecksum_RejectsWrongInstallerEntry()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        Assert.Throws<InvalidDataException>(() =>
            AppUpdateReleaseParser.ParseExpectedChecksum(
                $"{hash}  PPS-Setup-arm64.exe", "PPS-Setup-x64.exe", "SHA256SUMS.txt"));
    }

    [Fact]
    public void ParseExpectedChecksum_AcceptsMatchingSingleSha256Asset()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        Assert.Equal(hash, AppUpdateReleaseParser.ParseExpectedChecksum(
            hash, "PPS-Setup-x64.exe", "PPS-Setup-x64.exe.sha256"));
    }

    [Fact]
    public void Sha256Verification_AcceptsMatchingPayload()
    {
        var payload = Encoding.UTF8.GetBytes("PPS installer test payload");
        var expected = AppUpdateReleaseParser.ComputeSha256(payload);
        Assert.True(AppUpdateReleaseParser.VerifySha256(payload, expected));
    }

    [Fact]
    public void Sha256Verification_RejectsMismatchAndMalformedHash()
    {
        var payload = Encoding.UTF8.GetBytes("PPS installer test payload");
        var wrong = AppUpdateReleaseParser.ComputeSha256(Encoding.UTF8.GetBytes("different"));
        Assert.False(AppUpdateReleaseParser.VerifySha256(payload, wrong));
        Assert.False(AppUpdateReleaseParser.VerifySha256(payload, "not-a-sha256"));
    }
}
