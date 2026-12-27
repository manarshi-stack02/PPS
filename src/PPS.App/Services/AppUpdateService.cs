using PPS.PdfEngine;
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PPS.App.Services;

public enum AppUpdateCheckOutcome
{
    Unavailable,
    UpToDate,
    UpdateAvailable,
    NoRelease,
    InvalidRelease
}

public sealed record AppUpdateCheckResult(
    AppUpdateCheckOutcome Outcome,
    AppSemanticVersion CurrentVersion,
    AppUpdateReleaseMetadata? Release = null,
    string? ErrorMessage = null);

public sealed class AppUpdateService : IDisposable
{
    public const string LatestReleaseApiUrl =
        "https://api.github.com/repos/manarshi-stack02/PPS/releases/latest";

    // Startup checks are asynchronous. Allow slower or proxied connections without
    // keeping the UI thread blocked; the timeout is still strictly bounded.
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(45);
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly AppSemanticVersion _currentVersion;
    private bool _disposed;

    public AppSemanticVersion CurrentVersion => _currentVersion;

    public AppUpdateService(HttpClient? httpClient = null)
    {
        _currentVersion = AppSemanticVersion.FromAssemblyVersion(
            Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));

        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
        }
    }

    public async Task<AppUpdateCheckResult> CheckForLatestReleaseAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MetadataTimeout);
        var currentStage = "contacting the GitHub Releases API";

        try
        {
            using var releaseResponse = await SendGitHubGetAsync(
                LatestReleaseApiUrl, timeout.Token).ConfigureAwait(false);
            var releaseJson = await releaseResponse.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var release = AppUpdateReleaseParser.ParseReleaseJson(releaseJson);

            // GitHub now publishes a SHA-256 digest for release assets in the release
            // metadata. Prefer it to avoid a second network round-trip. Older releases
            // without a digest continue to use the signed-off SHA256SUMS asset.
            var checksum = release.InstallerAsset.Sha256;
            if (!AppUpdateReleaseParser.IsValidSha256(checksum))
            {
                currentStage = "retrieving the published SHA256SUMS asset";
                using var checksumResponse = await SendGitHubGetAsync(
                    release.ChecksumAsset.DownloadUrl, timeout.Token).ConfigureAwait(false);
                var checksumText = await checksumResponse.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                checksum = AppUpdateReleaseParser.ParseExpectedChecksum(
                    checksumText, release.InstallerAsset.Name, release.ChecksumAsset.Name);
            }

            release = release with { ExpectedSha256 = checksum };
            var outcome = release.Version.CompareTo(_currentVersion) > 0
                ? AppUpdateCheckOutcome.UpdateAvailable
                : AppUpdateCheckOutcome.UpToDate;

            return new AppUpdateCheckResult(outcome, _currentVersion, release);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new AppUpdateCheckResult(
                AppUpdateCheckOutcome.Unavailable,
                _currentVersion,
                ErrorMessage: $"The GitHub update check timed out after {MetadataTimeout.TotalSeconds:0} seconds while {currentStage}.");
        }
        catch (NoPublishedReleaseException)
        {
            return new AppUpdateCheckResult(AppUpdateCheckOutcome.NoRelease, _currentVersion);
        }
        catch (InvalidDataException exception)
        {
            return new AppUpdateCheckResult(
                AppUpdateCheckOutcome.InvalidRelease, _currentVersion, ErrorMessage: exception.Message);
        }
        catch (JsonException exception)
        {
            return new AppUpdateCheckResult(
                AppUpdateCheckOutcome.InvalidRelease,
                _currentVersion,
                ErrorMessage: $"GitHub returned release metadata that PPS could not read: {exception.Message}");
        }
        catch (HttpRequestException exception)
        {
            return new AppUpdateCheckResult(
                AppUpdateCheckOutcome.Unavailable,
                _currentVersion,
                ErrorMessage: $"GitHub request failed: {exception.Message}");
        }
        catch (Exception exception)
        {
            return new AppUpdateCheckResult(
                AppUpdateCheckOutcome.Unavailable,
                _currentVersion,
                ErrorMessage: $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    public async Task<string> DownloadVerifiedInstallerAsync(
        AppUpdateReleaseMetadata release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(release);

        if (!AppUpdateReleaseParser.IsValidSha256(release.ExpectedSha256))
            throw new InvalidDataException("The release does not contain a valid SHA-256 checksum.");

        var updateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PPS",
            "Updates",
            release.Version.ToString());
        Directory.CreateDirectory(updateDirectory);

        var installerName = Path.GetFileName(release.InstallerAsset.Name);
        if (!installerName.StartsWith("PPS-Setup-", StringComparison.OrdinalIgnoreCase) ||
            !installerName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected release asset is not a PPS Windows installer.");

        // Use a unique filename for each attempt. A previous installer may still be
        // inspected by Explorer or scanned by Defender; never overwrite that file.
        var uniqueName = $"{Path.GetFileNameWithoutExtension(installerName)}-{Guid.NewGuid():N}.exe";
        var destinationPath = Path.Combine(updateDirectory, uniqueName);
        var partialPath = destinationPath + ".partial";

        try
        {
            using var response = await SendGitHubGetAsync(
                release.InstallerAsset.DownloadUrl,
                cancellationToken,
                HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);

            var contentLength = response.Content.Headers.ContentLength;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int count;

            // The destination stream must be disposed before the verified partial
            // file is renamed. Declaring it with "await using var" in this try scope
            // kept it open through File.Move on Windows and caused a sharing violation.
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var destination = new FileStream(
                partialPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                while ((count = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, count);
                    await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    total += count;

                    if (contentLength is > 0)
                        progress?.Report(Math.Clamp(total / (double)contentLength.Value, 0, 1));
                }

                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            var actualHash = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualHash),
                    Convert.FromHexString(release.ExpectedSha256!)))
                throw new InvalidDataException(
                    "The downloaded installer failed SHA-256 verification. The file has been deleted and will not be executed.");

            await MoveVerifiedInstallerAsync(partialPath, destinationPath, cancellationToken).ConfigureAwait(false);
            progress?.Report(1.0);
            return destinationPath;
        }
        catch
        {
            // These are unique paths created by this download attempt; do not
            // delete another attempt's installer if it happens to be open.
            TryDelete(partialPath);
            TryDelete(destinationPath);
            throw;
        }
    }

    public static Process LaunchVerifiedInstaller(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
            throw new FileNotFoundException("The verified PPS installer could not be found.", installerPath);

        var fullPath = Path.GetFullPath(installerPath);
        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            WorkingDirectory = Path.GetDirectoryName(fullPath)!,
            UseShellExecute = true,
            Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS"
        };

        return Process.Start(startInfo)
            ?? throw new InvalidOperationException("Windows could not start the PPS installer.");
    }

    private async Task<HttpResponseMessage> SendGitHubGetAsync(
        string url,
        CancellationToken cancellationToken,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("The update URL is not a valid HTTPS URL.");

        var isLatestReleaseApi =
            string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(uri.AbsolutePath, "/repos/manarshi-stack02/PPS/releases/latest", StringComparison.OrdinalIgnoreCase);
        var isApiReleaseAsset =
            string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith(
                "/repos/manarshi-stack02/PPS/releases/assets/",
                StringComparison.OrdinalIgnoreCase);
        var isBrowserReleaseAsset =
            string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith(
                "/manarshi-stack02/PPS/releases/download/",
                StringComparison.OrdinalIgnoreCase);

        if (!isLatestReleaseApi && !isApiReleaseAsset && !isBrowserReleaseAsset)
            throw new InvalidDataException("The update URL is not an approved PPS GitHub release URL.");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd($"PPS-Desktop/{_currentVersion}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(
            isLatestReleaseApi ? "application/vnd.github+json" : "application/octet-stream"));

        if (isLatestReleaseApi || isApiReleaseAsset)
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        var response = await _httpClient.SendAsync(
            request, completionOption, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            if (string.Equals(url, LatestReleaseApiUrl, StringComparison.Ordinal))
                throw new NoPublishedReleaseException();

            throw new HttpRequestException("A PPS release asset was not found on GitHub.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            var reason = response.ReasonPhrase;
            response.Dispose();
            throw new HttpRequestException(
                $"GitHub returned HTTP {(int)status} ({reason}) for {uri.Host}{uri.AbsolutePath}.");
        }

        return response;
    }

    private sealed class NoPublishedReleaseException : Exception
    {
    }

    private static async Task MoveVerifiedInstallerAsync(
        string partialPath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 5;

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                // Destination names are unique, so no overwrite is required.
                File.Move(partialPath, destinationPath);
                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                // Antivirus and indexing services can briefly inspect a completed
                // download. Retry transient Windows sharing violations.
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of partial or unverified installer files.
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient) _httpClient.Dispose();
    }
}
