using PPS.App.Services;
using PPS.PdfEngine;
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace PPS.App;

public partial class MainWindow
{
    private readonly AppUpdateService _appUpdateService = new();
    private CancellationTokenSource? _updateDownloadCancellation;
    private AppUpdateReleaseMetadata? _availableRelease;
    private bool _automaticUpdateChecksEnabled = true;
    private bool _updateNotesExpanded;
    private bool _automaticUpdateCheckStarted;

    private void InitializeUpdateSettings()
    {
        _automaticUpdateChecksEnabled = AppUpdateSettingsStore.LoadAutomaticChecksEnabled();
        AutoUpdateCheckCheckBox.IsChecked = _automaticUpdateChecksEnabled;

        var version = AppSemanticVersion.FromAssemblyVersion(
            Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));
        AboutVersionText.Text = $"Version {version} · Offline Windows PDF reader and editor";
        SettingsInstalledVersionText.Text = $"Installed version: v{version}";
        FooterVersionText.Text = $"PPS · Version {version}";
    }

    private async void MainWindow_UpdateStartupCheck(object? sender, RoutedEventArgs e)
    {
        if (_automaticUpdateCheckStarted) return;
        _automaticUpdateCheckStarted = true;

        await Task.Delay(TimeSpan.FromSeconds(3));
        if (!IsVisible || !_automaticUpdateChecksEnabled) return;

        await CheckForUpdatesAsync(manual: false);
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(manual: true);

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (manual)
        {
            CheckForUpdatesButton.IsEnabled = false;
            UpdateCheckStatusText.Text = "Checking GitHub Releases...";
            SettingsDownloadAndInstallButton.Visibility = Visibility.Collapsed;
        }

        try
        {
            var result = await _appUpdateService.CheckForLatestReleaseAsync();

            switch (result.Outcome)
            {
                case AppUpdateCheckOutcome.UpdateAvailable when result.Release is not null:
                    _availableRelease = result.Release;
                    _updateNotesExpanded = false;
                    UpdateBannerTitle.Text = $"PPS {result.Release.TagName} is available";
                    UpdateBannerNotes.Text = string.IsNullOrWhiteSpace(result.Release.ReleaseNotes)
                        ? "No release notes were published."
                        : result.Release.ReleaseNotes.Trim();
                    UpdateBannerNotes.Visibility = Visibility.Collapsed;
                    WhatsNewButton.Content = "What's New";
                    WhatsNewButton.Visibility = string.IsNullOrWhiteSpace(result.Release.ReleaseNotes)
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                    UpdateNowButton.Content = "Update Now";
                    UpdateNowButton.IsEnabled = true;
                    UpdateNowButton.Visibility = Visibility.Visible;
                    UpdateDownloadProgressBar.Visibility = Visibility.Collapsed;
                    UpdateDownloadProgressText.Visibility = Visibility.Collapsed;
                    LaterUpdateButton.Content = "Later";
                    UpdateBanner.Visibility = Visibility.Visible;
                    UpdateCheckStatusText.Text = $"Update available: {result.Release.TagName}.";
                    SettingsDownloadAndInstallButton.Visibility = Visibility.Visible;
                    SettingsDownloadAndInstallButton.IsEnabled = true;
                    SettingsUpdateProgressPanel.Visibility = Visibility.Collapsed;
                    break;

                case AppUpdateCheckOutcome.UpToDate:
                    _availableRelease = null;
                    UpdateBanner.Visibility = Visibility.Collapsed;
                    UpdateCheckStatusText.Text = $"You're up to date (v{result.CurrentVersion}).";
                    SettingsDownloadAndInstallButton.Visibility = Visibility.Collapsed;
                    SettingsUpdateProgressPanel.Visibility = Visibility.Collapsed;
                    break;

                case AppUpdateCheckOutcome.NoRelease:
                    if (manual)
                        UpdateCheckStatusText.Text = "No public PPS release is available yet.";
                    SettingsDownloadAndInstallButton.Visibility = Visibility.Collapsed;
                    break;

                case AppUpdateCheckOutcome.InvalidRelease:
                    if (manual)
                    {
                        var detail = string.IsNullOrWhiteSpace(result.ErrorMessage)
                            ? string.Empty
                            : $"\nDetails: {result.ErrorMessage}";
                        UpdateCheckStatusText.Text =
                            "A release was found, but its metadata, installer or checksum could not be verified." + detail;
                    }
                    SettingsDownloadAndInstallButton.Visibility = Visibility.Collapsed;
                    break;

                default:
                    if (manual)
                    {
                        var detail = string.IsNullOrWhiteSpace(result.ErrorMessage)
                            ? "Check your internet connection and try again."
                            : result.ErrorMessage;
                        UpdateCheckStatusText.Text = $"Couldn't check for updates. {detail}";
                    }
                    SettingsDownloadAndInstallButton.Visibility = Visibility.Collapsed;
                    break;
            }
        }
        finally
        {
            if (manual)
                CheckForUpdatesButton.IsEnabled = true;
        }
    }

    private void AutoUpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        _automaticUpdateChecksEnabled = AutoUpdateCheckCheckBox.IsChecked == true;
        try
        {
            AppUpdateSettingsStore.SaveAutomaticChecksEnabled(_automaticUpdateChecksEnabled);
            UpdateCheckStatusText.Text = _automaticUpdateChecksEnabled
                ? "Automatic update checks are enabled."
                : "Automatic update checks are disabled. You can still check manually.";
        }
        catch (Exception exception)
        {
            UpdateCheckStatusText.Text = "Could not save the update preference: " + exception.Message;
        }
    }

    private void WhatsNew_Click(object sender, RoutedEventArgs e)
    {
        _updateNotesExpanded = !_updateNotesExpanded;
        UpdateBannerNotes.Visibility = _updateNotesExpanded ? Visibility.Visible : Visibility.Collapsed;
        WhatsNewButton.Content = _updateNotesExpanded ? "Hide Notes" : "What's New";
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e) =>
        await DownloadAndInstallUpdateAsync();

    private async void SettingsDownloadAndInstall_Click(object sender, RoutedEventArgs e) =>
        await DownloadAndInstallUpdateAsync();

    private async Task DownloadAndInstallUpdateAsync()
    {
        if (_availableRelease is null || _updateDownloadCancellation is not null)
            return;

        var release = _availableRelease;
        var cancellation = new CancellationTokenSource();
        _updateDownloadCancellation = cancellation;

        UpdateNowButton.IsEnabled = false;
        UpdateNowButton.Visibility = Visibility.Collapsed;
        UpdateDownloadProgressBar.Visibility = Visibility.Visible;
        UpdateDownloadProgressBar.Value = 0;
        UpdateDownloadProgressText.Visibility = Visibility.Visible;
        UpdateDownloadProgressText.Text = "Preparing verified download...";
        LaterUpdateButton.Content = "Cancel";
        LaterUpdateButton.IsEnabled = true;

        SettingsDownloadAndInstallButton.IsEnabled = false;
        SettingsDownloadAndInstallButton.Visibility = Visibility.Collapsed;
        SettingsUpdateProgressPanel.Visibility = Visibility.Visible;
        SettingsUpdateProgressBar.Value = 0;
        SettingsUpdateProgressText.Text = "Preparing verified download...";

        var progress = new Progress<double>(value =>
        {
            var percent = Math.Clamp(value * 100.0, 0, 100);
            UpdateDownloadProgressBar.Value = percent;
            UpdateDownloadProgressText.Text = $"Downloading and verifying · {value:P0}";
            SettingsUpdateProgressBar.Value = percent;
            SettingsUpdateProgressText.Text = $"Downloading and verifying · {value:P0}";
        });

        try
        {
            var installerPath = await _appUpdateService.DownloadVerifiedInstallerAsync(
                release, progress, cancellation.Token);

            UpdateDownloadProgressBar.Value = 100;
            UpdateDownloadProgressText.Text = "SHA-256 verified. Closing PPS to install...";
            SettingsUpdateProgressBar.Value = 100;
            SettingsUpdateProgressText.Text = "SHA-256 verified. Closing PPS to install...";

            _updateDownloadCancellation = null;
            Close();

            if (IsVisible)
            {
                const string message =
                    "The update is downloaded and verified. Save your open PDFs, then select Download & Install again.";
                UpdateDownloadProgressText.Text = message;
                UpdateDownloadProgressBar.Visibility = Visibility.Collapsed;
                UpdateNowButton.Visibility = Visibility.Visible;
                UpdateNowButton.IsEnabled = true;
                LaterUpdateButton.Content = "Later";
                SettingsUpdateProgressPanel.Visibility = Visibility.Collapsed;
                SettingsDownloadAndInstallButton.Visibility = Visibility.Visible;
                SettingsDownloadAndInstallButton.IsEnabled = true;
                UpdateCheckStatusText.Text = message;
                return;
            }

            AppUpdateService.LaunchVerifiedInstaller(installerPath);
        }
        catch (OperationCanceledException)
        {
            const string message = "Update download cancelled.";
            UpdateDownloadProgressText.Text = message;
            UpdateDownloadProgressBar.Visibility = Visibility.Collapsed;
            UpdateDownloadProgressText.Visibility = Visibility.Collapsed;
            UpdateNowButton.Visibility = Visibility.Visible;
            UpdateNowButton.IsEnabled = true;
            LaterUpdateButton.Content = "Later";
            LaterUpdateButton.IsEnabled = true;
            SettingsUpdateProgressText.Text = message;
            SettingsUpdateProgressPanel.Visibility = Visibility.Collapsed;
            SettingsDownloadAndInstallButton.Visibility = Visibility.Visible;
            SettingsDownloadAndInstallButton.IsEnabled = true;
            UpdateCheckStatusText.Text = message;
        }
        catch (Exception exception)
        {
            UpdateDownloadProgressText.Text = exception.Message;
            UpdateDownloadProgressBar.Visibility = Visibility.Collapsed;
            UpdateDownloadProgressText.Visibility = Visibility.Visible;
            UpdateNowButton.Visibility = Visibility.Visible;
            UpdateNowButton.IsEnabled = true;
            LaterUpdateButton.Content = "Later";
            LaterUpdateButton.IsEnabled = true;
            SettingsUpdateProgressText.Text = exception.Message;
            SettingsUpdateProgressPanel.Visibility = Visibility.Visible;
            SettingsDownloadAndInstallButton.Visibility = Visibility.Visible;
            SettingsDownloadAndInstallButton.IsEnabled = true;
            UpdateCheckStatusText.Text = exception.Message;
        }
        finally
        {
            if (ReferenceEquals(_updateDownloadCancellation, cancellation))
                _updateDownloadCancellation = null;

            cancellation.Dispose();
        }
    }

    private void LaterUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_updateDownloadCancellation is not null)
        {
            _updateDownloadCancellation.Cancel();
            LaterUpdateButton.IsEnabled = false;
            UpdateDownloadProgressText.Text = "Cancelling download...";
            return;
        }

        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private void MainWindow_UpdateClosed(object? sender, EventArgs e)
    {
        _updateDownloadCancellation?.Cancel();
        _updateDownloadCancellation?.Dispose();
        _updateDownloadCancellation = null;
        _appUpdateService.Dispose();
    }
}
