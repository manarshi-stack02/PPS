using Microsoft.Win32;
using PPS.App.Themes;
using System.Collections.Generic;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Security.Cryptography.X509Certificates;
using System.Globalization;
using PPS.PdfEngine;

namespace PPS.App;

public partial class MainWindow : Window
{
    public event Action<string>? ExternalPdfReady;

    private readonly ObservableCollection<WorkspaceDocumentEntry> _recentDocuments = [];
    private readonly ObservableCollection<WorkspaceDocumentEntry> _homeRecentDocuments = [];
    private readonly ObservableCollection<WorkspaceDocumentEntry> _bookmarks = [];
    private bool _isSidebarCollapsed = true;
    private bool _isHomeRecentGridView;
    private string _activeWorkspacePage = "Home";
    private bool _isLoadingSettings;
    private bool _closeConfirmed;
    private readonly List<X509Certificate2> _signingCertificates = [];
    private readonly ObservableCollection<string> _signatureSummaries = [];
    private readonly HashSet<string> _missingRecentToastShown = new(StringComparer.OrdinalIgnoreCase);

    private sealed record SigningCertificateChoice(X509Certificate2 Certificate, string DisplayName);

    private static readonly string WorkspaceDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Data");

    private static readonly string WorkspaceDataPath =
        Path.Combine(WorkspaceDataDirectory, "workspace.json");

    public MainWindow()
    {
        InitializeComponent();
        // Apply the native monitor work area when maximized so custom WindowChrome
        // never lets the PPS client area extend behind the Windows taskbar.
        MaximizeToWorkAreaBehavior.Attach(this);
        MainWindow_StateChanged(this, EventArgs.Empty);
        Loaded += MainWindow_EnsureStartupVisuals;
        Loaded += (_, _) => NotifyMissingRecentFiles();

        RecentDocumentsItemsControl.ItemsSource = _recentDocuments;
        HomeRecentDocumentsItemsControl.ItemsSource = _homeRecentDocuments;
        HomeRecentGridItemsControl.ItemsSource = _homeRecentDocuments;
        BookmarksListBox.ItemsSource = _bookmarks;
        ExistingSignaturesListBox.ItemsSource = _signatureSummaries;

        LoadWorkspaceState();
        InitializeSettingsControls();
        InitializeUpdateSettings();
        Loaded += MainWindow_UpdateStartupCheck;
        Closed += MainWindow_UpdateClosed;
        UpdateSettingsThemeState();
        UpdateThemeToggleIcon();
        ShowWorkspacePage("Home");
        SetSidebarCollapsed(true);
        UpdateActionContext();
    }



    private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeRestoreWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (ShellRootGrid is null)
            return;

        // The native maximize hook already constrains the window to the monitor
        // work area. Keep the shell flush to that usable area instead of adding an
        // artificial inset that reduces the available sidebar/footer height.
        ShellRootGrid.Margin = new Thickness(0);

        if (MaximizeRestoreIconPath is not null)
        {
            MaximizeRestoreIconPath.Data = (System.Windows.Media.Geometry)FindResource(
                WindowState == WindowState.Maximized ? "IconRestore" : "IconMaximize");
            MaximizeRestoreWindowButton.ToolTip = WindowState == WindowState.Maximized
                ? "Restore"
                : "Maximize";
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_closeConfirmed)
            return;

        var dirtyTabs = DocumentTabs.Items
            .OfType<TabItem>()
            .Where(tab => tab.Content is PdfDocumentView view && view.IsDirty)
            .ToArray();

        if (dirtyTabs.Length > 0)
        {
            var names = dirtyTabs
                .Select(tab => Path.GetFileName(tab.Tag as string ?? "Untitled PDF"))
                .ToArray();

            var documentList = string.Join(Environment.NewLine, names.Take(8));
            if (names.Length > 8)
                documentList += $"{Environment.NewLine}…and {names.Length - 8} more document(s).";

            var confirmed = StudioDialogService.Confirm(this, "Unsaved changes",
                $"The following PDF document(s) contain unsaved annotation or form changes:{Environment.NewLine}{Environment.NewLine}" +
                $"{documentList}{Environment.NewLine}{Environment.NewLine}" +
                "Close PPS and discard these changes?", "Close PPS", "Keep PPS");

            if (!confirmed)
            {
                e.Cancel = true;
                return;
            }
        }

        _closeConfirmed = true;

        // Release PDFium readers and background work before the application exits.
        foreach (var view in DocumentTabs.Items
                     .OfType<TabItem>()
                     .Select(tab => tab.Content)
                     .OfType<PdfDocumentView>())
        {
            view.Dispose();
        }

        foreach (var certificate in _signingCertificates)
            certificate.Dispose();
        _signingCertificates.Clear();
    }

    private void MainWindow_EnsureStartupVisuals(object sender, RoutedEventArgs e)
    {
        // Re-apply the compact rail after WPF has measured and loaded its templates.
        // This prevents the first collapsed layout from inheriting an empty-width icon host.
        SetSidebarCollapsed(_isSidebarCollapsed);
        RefreshHomeRecentDocuments();
    }

    private PdfDocumentView? ActiveDocumentView =>
        (DocumentTabs.SelectedItem as TabItem)?.Content as PdfDocumentView;

    private void InitializeSettingsControls()
    {
        _isLoadingSettings = true;
        try
        {
            DefaultZoomComboBox.SelectedItem = DefaultZoomComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(
                    item.Tag as string,
                    ThemeManager.DefaultZoomPercent.ToString(),
                    StringComparison.Ordinal));

            RecentDocumentsLimitComboBox.SelectedItem = RecentDocumentsLimitComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(
                    item.Tag as string,
                    ThemeManager.RecentDocumentsLimit.ToString(),
                    StringComparison.Ordinal));

            RememberLastPageCheckBox.IsChecked = ThemeManager.RememberLastPage;
            IncludeAnnotationsInPrintCheckBox.IsChecked = ThemeManager.IncludeAnnotationsInPrint;
            FitToPageOnPrintCheckBox.IsChecked = ThemeManager.FitToPageOnPrint;
            ConfirmBeforeOverwriteCheckBox.IsChecked = ThemeManager.ConfirmBeforeOverwrite;
        }
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void UpdateSettingsThemeState()
    {
        if (LightModeButton == null || DarkModeButton == null || ThemeSettingsStatusText == null)
            return;

        var activeStyle = (Style)FindResource("PrimaryButtonStyle");
        var normalStyle = (Style)FindResource("SecondaryButtonStyle");

        LightModeButton.Style = ThemeManager.IsDark ? normalStyle : activeStyle;
        DarkModeButton.Style = ThemeManager.IsDark ? activeStyle : normalStyle;

        ThemeSettingsStatusText.Text = ThemeManager.IsDark
            ? "Dark mode is active. Your preference is saved on this PC."
            : "Light mode is active. Your preference is saved on this PC.";
    }

    private void ApplyLightTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Apply(false);
        UpdateSettingsThemeState();
        DocumentStatusText.Text = "Light appearance applied and saved";
        UpdateThemeToggleIcon();
    }

    private void ApplyDarkTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Apply(true);
        UpdateSettingsThemeState();
        DocumentStatusText.Text = "Dark appearance applied and saved";
        UpdateThemeToggleIcon();
    }

    private void DefaultZoom_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingSettings || DefaultZoomComboBox?.SelectedItem is not ComboBoxItem item ||
            !int.TryParse(item.Tag as string, out var zoom))
            return;

        ThemeManager.SetDefaultZoomPercent(zoom);
        DocumentStatusText.Text = $"Default PDF zoom set to {zoom}%";
    }

    private void RememberLastPage_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettings)
            return;

        ThemeManager.SetRememberLastPage(RememberLastPageCheckBox.IsChecked == true);
    }

    private void IncludeAnnotationsInPrint_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettings)
            return;

        ThemeManager.SetIncludeAnnotationsInPrint(
            IncludeAnnotationsInPrintCheckBox.IsChecked == true);
    }

    private void FitToPageOnPrint_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettings)
            return;

        ThemeManager.SetFitToPageOnPrint(FitToPageOnPrintCheckBox.IsChecked == true);
    }

    private void ConfirmBeforeOverwrite_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettings)
            return;

        ThemeManager.SetConfirmBeforeOverwrite(
            ConfirmBeforeOverwriteCheckBox.IsChecked == true);
    }

    /// <summary>
    /// Opens PDFs supplied by Windows (file association, Open with, or another PPS instance)
    /// directly in document tabs and brings the reader window to the foreground.
    /// </summary>
}

public sealed class WorkspaceDocumentEntry : INotifyPropertyChanged
{
    private int _pageCount;
    private DateTime _lastOpenedUtc;
    private bool _isBookmarked;
    private bool _isSelected;

    public string FilePath { get; }
    public string DisplayName { get; }
    public string FolderPath { get; }
    public int PageCount => _pageCount;
    public DateTime LastOpenedUtc => _lastOpenedUtc;
    public bool IsAvailable => File.Exists(FilePath);
    public string AvailabilityDisplay => IsAvailable ? string.Empty : "File not found";

    public bool IsBookmarked
    {
        get => _isBookmarked;
        set
        {
            if (_isBookmarked == value) return;
            _isBookmarked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBookmarked)));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string PageCountDisplay =>
        PageCount == 1 ? "1 page" : PageCount > 1 ? $"{PageCount} pages" : "Page count pending";

    public string FileSizeDisplay
    {
        get
        {
            try
            {
                if (!File.Exists(FilePath)) return "File not found";
                return FormatSize(new FileInfo(FilePath).Length);
            }
            catch (IOException) { return "Unknown size"; }
            catch (UnauthorizedAccessException) { return "Unavailable"; }
        }
    }

    public string LastOpenedDisplay
    {
        get
        {
            if (LastOpenedUtc == default) return "Previously opened";
            var local = LastOpenedUtc.ToLocalTime();
            if (local.Date == DateTime.Today) return $"Today, {local:hh:mm tt}";
            if (local.Date == DateTime.Today.AddDays(-1)) return $"Yesterday, {local:hh:mm tt}";
            return local.ToString("dd MMM yyyy, hh:mm tt");
        }
    }

    public string DetailsLine => IsAvailable
        ? $"{PageCountDisplay}  ·  {FileSizeDisplay}  ·  {LastOpenedDisplay}"
        : $"{PageCountDisplay}  ·  File not found";

    public WorkspaceDocumentEntry(string filePath, int pageCount = 0,
        DateTime lastOpenedUtc = default, bool isBookmarked = false, bool isSelected = false)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A document path is required.", nameof(filePath));
        try { FilePath = Path.GetFullPath(filePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            FilePath = filePath.Trim();
        }
        DisplayName = Path.GetFileName(FilePath);
        if (string.IsNullOrWhiteSpace(DisplayName)) DisplayName = FilePath;
        FolderPath = Path.GetDirectoryName(FilePath) ?? string.Empty;
        _pageCount = Math.Max(0, pageCount);
        _lastOpenedUtc = lastOpenedUtc;
        _isBookmarked = isBookmarked;
        _isSelected = isSelected;
    }

    public void UpdateMetadata(int pageCount, DateTime lastOpenedUtc)
    {
        _pageCount = Math.Max(0, pageCount);
        _lastOpenedUtc = lastOpenedUtc;
        OnMetadataChanged();
    }

    public void RefreshFileMetadata() => OnMetadataChanged();

    private void OnMetadataChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageCountDisplay)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastOpenedUtc)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastOpenedDisplay)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailabilityDisplay)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileSizeDisplay)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailsLine)));
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KB";
        return $"{bytes / (1024d * 1024d):0.#} MB";
    }
}

public sealed class WorkspaceRecentFile
{
    public string FilePath { get; set; } = string.Empty;
    public int PageCount { get; set; }
    public DateTime LastOpenedUtc { get; set; }
}

public sealed class WorkspaceState
{
    public List<string> RecentFiles { get; set; } = [];
    public List<WorkspaceRecentFile>? RecentDocuments { get; set; } = [];
    public List<string> Bookmarks { get; set; } = [];
}
