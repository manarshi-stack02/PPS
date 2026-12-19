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
        Loaded += MainWindow_EnsureStartupVisuals;
        Loaded += (_, _) => NotifyMissingRecentFiles();

        RecentDocumentsItemsControl.ItemsSource = _recentDocuments;
        HomeRecentDocumentsItemsControl.ItemsSource = _homeRecentDocuments;
        BookmarksListBox.ItemsSource = _bookmarks;
        ExistingSignaturesListBox.ItemsSource = _signatureSummaries;

        LoadWorkspaceState();
        InitializeSettingsControls();
        UpdateSettingsThemeState();
        UpdateThemeToggleIcon();
        ShowWorkspacePage("Home");
        SetSidebarCollapsed(true);
        UpdateActionContext();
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

    private void RecentDocumentsLimit_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingSettings ||
            RecentDocumentsLimitComboBox?.SelectedItem is not ComboBoxItem item ||
            !int.TryParse(item.Tag as string, out var limit))
            return;

        ThemeManager.SetRecentDocumentsLimit(limit);
        while (_recentDocuments.Count > limit)
            _recentDocuments.RemoveAt(_recentDocuments.Count - 1);

        RefreshHomeRecentDocuments();
        SaveWorkspaceState();
        DocumentStatusText.Text = $"Recent documents limit set to {limit}";
    }

    private void ClearRecentDocuments_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = StudioDialogService.Confirm(this, "Clear recent documents",
            "Clear the recent documents list? This will not delete any PDF files or bookmarks.",
            "Clear list", "Cancel");

        if (!confirmed)
            return;

        _recentDocuments.Clear();
        RefreshHomeRecentDocuments();
        SaveWorkspaceState();
        DocumentStatusText.Text = "Recent documents history cleared";
    }

    private void ClearBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = StudioDialogService.Confirm(this, "Clear bookmarks",
            "Remove all PPS bookmarks? This will not delete any PDF files.",
            "Clear bookmarks", "Cancel");

        if (!confirmed)
            return;

        _bookmarks.Clear();
        SaveWorkspaceState();
        DocumentStatusText.Text = "Bookmarks cleared";
    }

    private void ShowWorkspacePage(string page)
    {
        _activeWorkspacePage = page;

        // Clear the active document selection without closing any open PDF tabs.
        DocumentTabs.SelectedItem = null;
        DocumentTopBar.Visibility = Visibility.Collapsed;
        WorkspaceTopBar.Visibility = Visibility.Visible;
        DocumentTabs.Visibility = Visibility.Visible;

        SidebarContextInfoPanel.Visibility = Visibility.Collapsed;
        DocumentContentHost.Visibility = Visibility.Collapsed;
        WorkspacePagesGrid.Visibility = Visibility.Visible;

        HomePage.Visibility = page == "Home" ? Visibility.Visible : Visibility.Collapsed;
        RecentPage.Visibility = page == "Recent" ? Visibility.Visible : Visibility.Collapsed;
        BookmarksPage.Visibility = page == "Bookmarks" ? Visibility.Visible : Visibility.Collapsed;
        OrganisePage.Visibility = page == "Organise Pages" ? Visibility.Visible : Visibility.Collapsed;
        SignProtectPage.Visibility = page == "Sign & Protect" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        WorkspaceBreadcrumbText.Text = $"Workspace / {page}";
        WorkspaceTitleText.Text = page == "Home" ? "Personal PDF Studio" : page;

        SetNavigationState(page);
        RefreshHomeRecentDocuments();

        DocumentStatusText.Text = page switch
        {
            "Home" => "Home · Offline workspace",
            "Recent" => "Recent documents on this device",
            "Bookmarks" => "Your bookmarked PDFs",
            "Organise Pages" => "Organise Pages · Page management workspace",
            "Sign & Protect" => "Sign & Protect · Workspace",
            "Settings" => "PPS preferences · Stored on this PC",
            _ => "Offline workspace"
        };
    }

    private void SetNavigationState(string page)
    {
        var activeStyle = (Style)FindResource("NavigationActiveButtonStyle");
        var normalStyle = (Style)FindResource("NavigationButtonStyle");

        HomeNavButton.Style = page == "Home" ? activeStyle : normalStyle;
        RecentNavButton.Style = page == "Recent" ? activeStyle : normalStyle;
        BookmarksNavButton.Style = page == "Bookmarks" ? activeStyle : normalStyle;
        OrganiseNavButton.Style = page == "Organise Pages" ? activeStyle : normalStyle;
        PdfEditorNavButton.Style = page == "PDF Editor" ? activeStyle : normalStyle;
        SignProtectNavButton.Style = page == "Sign & Protect" ? activeStyle : normalStyle;
    }

    private void Home_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Home");
    private void RecentDocuments_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Recent");
    private void Bookmarks_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Bookmarks");
    private void OrganisePages_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Organise Pages");
    private async void SignProtect_Click(object sender, RoutedEventArgs e)
    {
        var activePath = ActiveDocumentView?.FilePath ??
                         (GetMostRecentlyOpenedDocumentTab()?.Content as PdfDocumentView)?.FilePath;
        ShowWorkspacePage("Sign & Protect");
        if (!string.IsNullOrWhiteSpace(activePath))
        {
            SignPdfPathTextBox.Text = activePath;
            await RefreshSignatureStatusAsync(activePath);
        }
    }

    private void UseOpenPdfForSigning_Click(object sender, RoutedEventArgs e)
    {
        var path = ActiveDocumentView?.FilePath ??
                   (GetMostRecentlyOpenedDocumentTab()?.Content as PdfDocumentView)?.FilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            SignStatusText.Text = "Open a PDF first, or browse to a document.";
            return;
        }

        SignPdfPathTextBox.Text = path;
        _ = RefreshSignatureStatusAsync(path);
    }

    private async void BrowseSignPdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select PDF to sign",
            Filter = "PDF documents (*.pdf)|*.pdf",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        SignPdfPathTextBox.Text = dialog.FileName;
        await RefreshSignatureStatusAsync(dialog.FileName);
    }

    private void LoadPfxCertificate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load signing certificate",
            Filter = "PKCS#12 certificates (*.pfx;*.p12)|*.pfx;*.p12",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                dialog.FileName,
                PfxPasswordBox.Password,
                X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
            if (!certificate.HasPrivateKey)
            {
                certificate.Dispose();
                throw new InvalidOperationException("The selected PFX/P12 does not contain a private key.");
            }

            ReplaceSigningCertificates([certificate]);
            PfxPasswordBox.Clear();
            SignStatusText.Text = "Certificate loaded · " + certificate.GetNameInfo(X509NameType.SimpleName, false);
        }
        catch (Exception ex)
        {
            PfxPasswordBox.Clear();
            SignStatusText.Text = "Could not load certificate: " + ex.Message;
        }
    }

    private void LoadWindowsCertificateStore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var certificates = store.Certificates
                .OfType<X509Certificate2>()
                .Where(certificate => certificate.HasPrivateKey)
                .ToList();

            ReplaceSigningCertificates(certificates);
            SignStatusText.Text = certificates.Count == 0
                ? "No certificates with an accessible private key were found in Current User · Personal."
                : $"Loaded {certificates.Count} certificate(s) from Windows Certificate Store.";
        }
        catch (Exception ex)
        {
            SignStatusText.Text = "Could not read Windows Certificate Store: " + ex.Message;
        }
    }

    private void ReplaceSigningCertificates(IEnumerable<X509Certificate2> certificates)
    {
        foreach (var old in _signingCertificates)
        {
            if (!certificates.Contains(old))
                old.Dispose();
        }

        _signingCertificates.Clear();
        _signingCertificates.AddRange(certificates);
        var choices = _signingCertificates
            .Select(certificate => new SigningCertificateChoice(
                certificate,
                $"{certificate.GetNameInfo(X509NameType.SimpleName, false)} · Expires {certificate.NotAfter:dd MMM yyyy}"))
            .ToArray();

        SigningCertificateComboBox.ItemsSource = choices;
        SigningCertificateComboBox.DisplayMemberPath = nameof(SigningCertificateChoice.DisplayName);
        SigningCertificateComboBox.SelectedIndex = choices.Length > 0 ? 0 : -1;
    }

    private async void SignPdf_Click(object sender, RoutedEventArgs e)
    {
        var pdfPath = SignPdfPathTextBox.Text.Trim();
        if (!File.Exists(pdfPath))
        {
            SignStatusText.Text = "Choose an existing PDF before signing.";
            return;
        }

        if (SigningCertificateComboBox.SelectedItem is not SigningCertificateChoice choice)
        {
            SignStatusText.Text = "Load a PFX/P12 certificate or select one from Windows Certificate Store.";
            return;
        }

        if (!int.TryParse(SignaturePageNumberTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var page) ||
            !double.TryParse(SignatureXTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !double.TryParse(SignatureYTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !double.TryParse(SignatureWidthTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) ||
            !double.TryParse(SignatureHeightTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var height))
        {
            SignStatusText.Text = "Enter valid page and rectangle coordinates in PDF points.";
            return;
        }

        var saveDialog = new SaveFileDialog
        {
            Title = "Save digitally signed PDF",
            FileName = Path.GetFileNameWithoutExtension(pdfPath) + "-signed.pdf",
            InitialDirectory = Path.GetDirectoryName(pdfPath),
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (saveDialog.ShowDialog(this) != true) return;

        SignPdfButton.IsEnabled = false;
        SignStatusText.Text = "Applying visible stamp and creating detached certificate signature…";
        try
        {
            await Task.Run(() => PdfSignatureService.Sign(
                pdfPath,
                saveDialog.FileName,
                choice.Certificate,
                page,
                x,
                y,
                width,
                height));

            SignPdfPathTextBox.Text = saveDialog.FileName;
            await RefreshSignatureStatusAsync(saveDialog.FileName);
            SignStatusText.Text = "Signed PDF saved · The original file was not modified.";
        }
        catch (Exception ex)
        {
            SignStatusText.Text = "Signing failed: " + ex.Message;
        }
        finally
        {
            SignPdfButton.IsEnabled = true;
        }
    }

    private async Task RefreshSignatureStatusAsync(string path)
    {
        _signatureSummaries.Clear();
        if (!File.Exists(path))
        {
            _signatureSummaries.Add("PDF not found.");
            return;
        }

        try
        {
            var signatures = await Task.Run(() => PdfSignatureService.ReadSignatures(path));
            if (signatures.Count == 0)
            {
                _signatureSummaries.Add("No embedded digital signatures found.");
                return;
            }

            foreach (var signature in signatures)
                _signatureSummaries.Add($"{signature.SignerName} · {signature.SigningDate} · {signature.Status}");
        }
        catch (Exception ex)
        {
            _signatureSummaries.Add("Could not inspect signatures: " + ex.Message);
        }
    }
    private void Settings_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Settings");

    private void BackToRecent_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Recent");

    private void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Toggle();
        UpdateSettingsThemeState();
        UpdateThemeToggleIcon();
    }

    private void UpdateThemeToggleIcon()
    {
        ThemeToggleIconPath.Data = (Geometry)FindResource(ThemeManager.IsDark ? "IconSun" : "IconMoon");
        ThemeToggleButton.ToolTip = ThemeManager.IsDark ? "Switch to light mode" : "Switch to dark mode";
    }

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        SetSidebarCollapsed(!_isSidebarCollapsed);
    }

    private void SetSidebarCollapsed(bool collapsed)
    {
        _isSidebarCollapsed = collapsed;

        // Keep the sidebar as a permanently painted navy surface. The rail width is
        // constrained in XAML and here so a first-layout pass cannot collapse it to zero.
        SidebarSurface.Visibility = Visibility.Visible;
        SidebarSurface.Background = new SolidColorBrush(Color.FromRgb(15, 27, 47));
        SidebarSurface.Opacity = 1;
        SidebarWidthColumn.MinWidth = 64;
        SidebarWidthColumn.MaxWidth = 248;
        SidebarWidthColumn.Width = new GridLength(collapsed ? 64 : 248);
        SidebarNavigationPanel.Visibility = Visibility.Visible;
        SidebarUtilityPanel.Visibility = Visibility.Visible;
        SidebarUtilityButtons.Visibility = Visibility.Visible;
        SidebarDropZone.Visibility = Visibility.Visible;
        SidebarDropPath.Visibility = Visibility.Visible;
        SidebarCollapsedLogo.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarBrandPanel.Visibility = Visibility.Visible;
        SidebarExpandedLogo.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarCollapsedLogo.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarBrandPanel.Padding = collapsed ? new Thickness(4) : new Thickness(0);
        SidebarBrandPanel.Margin = collapsed
            ? new Thickness(8, 12, 8, 18)
            : new Thickness(12, 18, 12, 26);
        SidebarNavigationPanel.Margin = collapsed ? new Thickness(8, 0, 8, 0) : new Thickness(17, 0, 17, 0);
        SidebarWorkspaceLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarToolsLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarContextInfoPanel.Visibility = collapsed || ActiveDocumentView == null
            ? Visibility.Collapsed : Visibility.Visible;
        SidebarDropZone.Width = collapsed ? 40 : double.NaN;
        SidebarDropZone.Height = collapsed ? 40 : double.NaN;
        SidebarUtilityPanel.Margin = collapsed ? new Thickness(6, 8, 6, 8) : new Thickness(12, 8, 12, 12);
        SidebarDropZone.Padding = collapsed ? new Thickness(0) : new Thickness(10);
        SidebarDropZone.MinHeight = collapsed ? 40 : 48;
        SidebarDropZone.Margin = collapsed
            ? new Thickness(0, 0, 0, 10)
            : new Thickness(0, 0, 0, 12);
        SidebarDropText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarDropPath.Data = (Geometry)FindResource(collapsed ? "IconPlus" : "IconUpload");
        SidebarDropOutline.Visibility = Visibility.Visible;
        SidebarDropPath.Opacity = 1;
        SidebarUtilityButtons.Orientation = collapsed ? Orientation.Vertical : Orientation.Horizontal;
        SidebarUtilityButtons.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var utilityButton in SidebarUtilityButtons.Children.OfType<Button>())
        {
            utilityButton.Visibility = Visibility.Visible;
            utilityButton.Opacity = 1;
            utilityButton.MinWidth = 32;
            utilityButton.MinHeight = 32;
            utilityButton.Width = 32;
            utilityButton.Height = 32;
            utilityButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            utilityButton.VerticalContentAlignment = VerticalAlignment.Center;
            if (utilityButton.Content is System.Windows.Shapes.Path utilityIcon)
            {
                utilityIcon.Visibility = Visibility.Visible;
                utilityIcon.Opacity = 1;
            }
        }
        SidebarToggleButton.ToolTip = collapsed ? "Expand sidebar" : "Collapse sidebar";

        var navButtons = new[] { HomeNavButton, RecentNavButton, BookmarksNavButton,
            OrganiseNavButton, PdfEditorNavButton, SignProtectNavButton };
        foreach (var button in navButtons)
        {
            button.Visibility = Visibility.Visible;
            button.Opacity = 1;
            button.MinWidth = collapsed ? 44 : 0;
            button.MinHeight = 42;
            button.Width = collapsed ? 44 : double.NaN;
            button.Height = collapsed ? 42 : double.NaN;
            button.Padding = collapsed ? new Thickness(0) : new Thickness(12, 11, 12, 11);
            button.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            var stack = button.Content as StackPanel;
            if (stack == null) continue;
            stack.Orientation = Orientation.Horizontal;
            stack.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            stack.VerticalAlignment = VerticalAlignment.Center;
            var path = stack.Children.OfType<System.Windows.Shapes.Path>().FirstOrDefault();
            if (path != null)
            {
                path.Visibility = Visibility.Visible;
                path.Opacity = 1;
                path.Width = 16;
                path.Height = 16;
                path.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 12, 0);
            }
            var label = stack.Children.OfType<TextBlock>().FirstOrDefault();
            if (label != null)
            {
                button.ToolTip = collapsed ? label.Text : null;
                label.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        if (collapsed)
        {
            SidebarDropOutline.Stroke = new SolidColorBrush(Color.FromRgb(51, 65, 85));
            SidebarDropPath.Stroke = (Brush)FindResource("TextSecondaryBrush");
        }
        UpdateSidebarContext();
    }

    private void UpdateSidebarContext(PdfDocumentView? view = null)
    {
        view ??= ActiveDocumentView;
        if (view == null || _isSidebarCollapsed)
        {
            SidebarContextInfoPanel.Visibility = Visibility.Collapsed;
            return;
        }

        SidebarFileInfoText.Text = $"{(view.PageCount == 1 ? "1 page" : $"{view.PageCount} pages")}  •  {view.FileSizeDisplay}";
        SidebarContextInfoPanel.Visibility = Visibility.Visible;
        SidebarUnsavedDot.Visibility = view.IsDirty ? Visibility.Visible : Visibility.Collapsed;
        SidebarUnsavedText.Visibility = view.IsDirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SidebarDropZone_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        SetSidebarDropVisual(true);
    }

    private void SidebarDropZone_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (SidebarDropZone.IsMouseOver) return;
        SetSidebarDropVisual(false);
    }

    private void SetSidebarDropVisual(bool isHover)
    {
        SidebarDropOutline.Stroke = new SolidColorBrush(isHover
            ? Color.FromRgb(242, 92, 67)
            : Color.FromRgb(51, 65, 85));
        SidebarDropZone.Background = new SolidColorBrush(isHover
            ? Color.FromRgb(32, 54, 83)
            : Color.FromRgb(23, 38, 60));
        SidebarDropPath.Stroke = new SolidColorBrush(isHover
            ? Color.FromRgb(242, 92, 67)
            : Color.FromRgb(203, 213, 225));
        SidebarDropText.Foreground = new SolidColorBrush(isHover
            ? Color.FromRgb(242, 92, 67)
            : Color.FromRgb(203, 213, 225));
    }

    private void MainWindow_PreviewDragOver(object sender, DragEventArgs e)
    {
        var paths = GetDroppedPdfPaths(e);
        var accepted = paths.Length > 0;
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        SetSidebarDropVisual(accepted && SidebarDropZone.IsMouseOver);
        e.Handled = true;
    }

    private void MainWindow_PreviewDrop(object sender, DragEventArgs e)
    {
        var paths = GetDroppedPdfPaths(e);
        SetSidebarDropVisual(false);
        if (paths.Length > 0)
        {
            e.Effects = DragDropEffects.Copy;
            HandleExternalOpenRequest(paths);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private static string[] GetDroppedPdfPaths(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];
        return paths.Where(path => !string.IsNullOrWhiteSpace(path) &&
                string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(path)).ToArray();
    }

    private TabItem? GetMostRecentlyOpenedDocumentTab()
    {
        foreach (var recent in _recentDocuments)
        {
            var matchingTab = DocumentTabs.Items
                .OfType<TabItem>()
                .FirstOrDefault(tab =>
                    string.Equals(tab.Tag as string, recent.FilePath, StringComparison.OrdinalIgnoreCase));

            if (matchingTab != null)
                return matchingTab;
        }

        return null;
    }

    private void ReaderCard_Click(object sender, MouseButtonEventArgs e)
    {
        var tab = GetMostRecentlyOpenedDocumentTab();
        if (tab != null)
            DocumentTabs.SelectedItem = tab;
        else
            OpenPdf_Click(this, new RoutedEventArgs());

        e.Handled = true;
    }

    private void EditorCard_Click(object sender, MouseButtonEventArgs e)
    {
        var tab = GetMostRecentlyOpenedDocumentTab();
        if (tab != null)
        {
            DocumentTabs.SelectedItem = tab;
            ActiveDocumentView?.SetEditorMode();
        }
        else
        {
            OpenPdf_Click(this, new RoutedEventArgs());
            ActiveDocumentView?.SetEditorMode();
        }

        e.Handled = true;
    }

    private void ManagePagesCard_Click(object sender, MouseButtonEventArgs e)
    {
        ShowWorkspacePage("Organise Pages");
        e.Handled = true;
    }

    private void PdfEditor_Click(object sender, RoutedEventArgs e)
    {
        var tab = DocumentTabs.SelectedItem as TabItem ?? GetMostRecentlyOpenedDocumentTab();
        if (tab?.Content is not PdfDocumentView view)
        {
            ShowEditorUnavailableToast();
            return;
        }

        DocumentTabs.SelectedItem = tab;
        view.SetEditorMode();
    }

    private void OpenPdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open PDF Document",
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
            OpenPdfInTab(dialog.FileName);
    }

    /// <summary>
    /// Opens PDFs supplied by Windows (file association, Open with, or another PPS instance)
    /// directly in document tabs and brings the reader window to the foreground.
    /// </summary>
    public void HandleExternalOpenRequest(IEnumerable<string> filePaths)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => HandleExternalOpenRequest(filePaths)));
            return;
        }

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        if (!IsVisible)
            Show();

        Activate();

        var requestedPaths = filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path.Trim().Trim('"')))
            .Where(path => string.Equals(
                Path.GetExtension(path),
                ".pdf",
                StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var path in requestedPaths)
        {
            if (!File.Exists(path))
            {
                DocumentStatusText.Text = $"PDF file not found: {Path.GetFileName(path)}";
                continue;
            }

            OpenPdfInTab(path);

            // Attach before WPF raises the newly-created reader's Loaded event.
            if (ActiveDocumentView is { } openedView)
            {
                var view = openedView;
                view.DocumentReady += (_, _) => ExternalPdfReady?.Invoke(view.FilePath);
            }
        }

        if (requestedPaths.Length == 0)
            DocumentStatusText.Text = "PPS is ready · Open a PDF to begin";
    }

    private void OpenPdfInTab(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;
        if (!File.Exists(filePath))
        {
            ShowMissingRecentFile(filePath);
            return;
        }

        var fullPath = Path.GetFullPath(filePath);

        var existingTab = DocumentTabs.Items
            .OfType<TabItem>()
            .FirstOrDefault(tab =>
                string.Equals(tab.Tag as string, fullPath, StringComparison.OrdinalIgnoreCase));

        if (existingTab != null)
        {
            DocumentTabs.SelectedItem = existingTab;
            return;
        }

        var view = new PdfDocumentView(fullPath);
        var tab = new TabItem
        {
            Content = view,
            Tag = fullPath
        };

        UpdateDocumentTabHeader(tab, Path.GetFileName(fullPath), false);

        view.DocumentReady += (_, _) =>
        {
            UpdateRecentDocumentMetadata(view.FilePath, view.PageCount);
            if (DocumentTabs.SelectedItem == tab) UpdateSidebarContext(view);
        };
        view.DocumentSaved += (_, _) => UpdateRecentDocumentMetadata(view.FilePath, view.PageCount);
        view.DirtyChanged += (_, _) =>
        {
            UpdateDocumentTabHeader(tab, Path.GetFileName(view.FilePath), view.IsDirty);
            if (DocumentTabs.SelectedItem == tab) UpdateSidebarContext(view);
        };
        view.FilePathChanged += (_, _) =>
        {
            tab.Tag = view.FilePath;
            UpdateDocumentTabHeader(tab, Path.GetFileName(view.FilePath), view.IsDirty);
            AddRecentDocument(view.FilePath);
            UpdateSidebarContext(view);
        };

        DocumentTabs.Items.Add(tab);
        DocumentTabs.Visibility = Visibility.Visible;
        DocumentTabs.SelectedItem = tab;

        AddRecentDocument(fullPath);

        DocumentStatusText.Text = $"Opening {Path.GetFileName(fullPath)} · Offline";
    }

    private void UpdateDocumentTabHeader(TabItem tab, string displayName, bool isDirty)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        panel.Children.Add(new TextBlock
        {
            Text = isDirty ? $"{displayName} *" : displayName,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 230,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var closeButton = new Button
        {
            Content = "×",
            Tag = tab,
            Padding = new Thickness(5, 0, 5, 0),
            Margin = new Thickness(7, 0, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            FontSize = 14,
            Cursor = Cursors.Hand,
            ToolTip = "Close document tab",
            Focusable = false
        };
        closeButton.Click += CloseDocumentTab_Click;
        panel.Children.Add(closeButton);

        tab.Header = panel;
        tab.ToolTip = displayName;
    }

    private void DocumentTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is TabItem tab && tab.Content is PdfDocumentView view)
        {
            DocumentTabs.Visibility = Visibility.Visible;
            DocumentTopBar.Visibility = Visibility.Visible;
            WorkspaceTopBar.Visibility = Visibility.Collapsed;
            WorkspacePagesGrid.Visibility = Visibility.Collapsed;
            DocumentContentHost.Visibility = Visibility.Visible;
            WorkspaceBreadcrumbText.Text = string.Empty;
            WorkspaceTitleText.Text = Path.GetFileName(view.FilePath);
            UpdateSidebarContext(view);
        }
        else
        {
            DocumentTopBar.Visibility = Visibility.Collapsed;
            WorkspaceTopBar.Visibility = Visibility.Visible;
            DocumentContentHost.Visibility = Visibility.Collapsed;
            WorkspacePagesGrid.Visibility = Visibility.Visible;
            WorkspaceBreadcrumbText.Text = $"Workspace / {_activeWorkspacePage}";
            WorkspaceTitleText.Text = _activeWorkspacePage == "Home" ? "Personal PDF Studio" : _activeWorkspacePage;
            SidebarContextInfoPanel.Visibility = Visibility.Collapsed;
        }

        UpdateActionContext();
    }

    private void UpdateActionContext()
    {
        PdfEditorNavButton.IsEnabled = DocumentTabs.Items.Count > 0;
        PdfEditorNavButton.ToolTip = DocumentTabs.Items.Count > 0
            ? "Select the most recently opened PDF and activate highlighting"
            : "Open a PDF to use the editor";
    }

    private void CloseDocumentTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not TabItem tab)
            return;

        CloseDocumentTab(tab);
        e.Handled = true;
    }

    private void CloseDocumentTab(TabItem tab)
    {
        if (tab.Content is not PdfDocumentView view)
            return;

        var documentWasActive = DocumentContentHost.Visibility == Visibility.Visible &&
                                DocumentTabs.SelectedItem == tab;

        if (view.IsDirty)
        {
            var confirmed = StudioDialogService.Confirm(this, "Close PDF tab",
                "This document has unsaved annotations or form fields. Close this tab and discard those unsaved changes?",
                "Discard changes", "Keep editing");

            if (!confirmed)
                return;
        }

        view.Dispose();
        DocumentTabs.Items.Remove(tab);

        if (DocumentTabs.Items.Count == 0)
        {
            DocumentTabs.Visibility = Visibility.Collapsed;
            DocumentContentHost.Visibility = Visibility.Collapsed;

            if (documentWasActive)
                ShowWorkspacePage("Home");
        }
        else if (documentWasActive)
        {
            var remaining = DocumentTabs.Items.OfType<TabItem>().LastOrDefault();
            DocumentTabs.SelectedItem = remaining;
        }

        DocumentStatusText.Text = "Ready · Offline workspace";
        UpdateActionContext();
    }

    private void BookmarksListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BookmarksListBox.SelectedItem is WorkspaceDocumentEntry entry)
            OpenPdfInTab(entry.FilePath);
    }

    private void AddRecentDocument(string path)
    {
        var existing = _recentDocuments.FirstOrDefault(item =>
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
            _recentDocuments.Remove(existing);

        var pageCount = existing?.PageCount ?? 0;
        var wasSelected = existing?.IsSelected ?? false;
        _recentDocuments.Insert(0, new WorkspaceDocumentEntry(path, pageCount, DateTime.UtcNow,
            _bookmarks.Any(item => string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase)),
            wasSelected));

        while (_recentDocuments.Count > ThemeManager.RecentDocumentsLimit)
            _recentDocuments.RemoveAt(_recentDocuments.Count - 1);

        RefreshHomeRecentDocuments();
        SaveWorkspaceState();
    }

    private void UpdateRecentDocumentMetadata(string path, int pageCount)
    {
        var existing = _recentDocuments.FirstOrDefault(item =>
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            AddRecentDocument(path);
            existing = _recentDocuments.FirstOrDefault(item =>
                string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));
        }
        if (existing == null) return;

        existing.IsBookmarked = _bookmarks.Any(item =>
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));
        existing.UpdateMetadata(pageCount, DateTime.UtcNow);
        existing.RefreshFileMetadata();
        RefreshHomeRecentDocuments();
        SaveWorkspaceState();
    }

    private void RefreshHomeRecentDocuments()
    {
        _homeRecentDocuments.Clear();
        // Keep missing paths visible so users can remove them from Recent.
        foreach (var item in _recentDocuments.Take(5))
        {
            item.RefreshFileMetadata();
            _homeRecentDocuments.Add(item);
        }

        var hasRecentDocuments = _homeRecentDocuments.Count > 0;
        HomeRecentDocumentsItemsControl.Visibility = hasRecentDocuments ? Visibility.Visible : Visibility.Collapsed;
        HomeRecentEmptyState.Visibility = hasRecentDocuments ? Visibility.Collapsed : Visibility.Visible;
        RecentEmptyText.Visibility = hasRecentDocuments ? Visibility.Collapsed : Visibility.Visible;
        NotifyMissingRecentFiles();
    }

    private void NotifyMissingRecentFiles()
    {
        if (!IsLoaded) return;
        foreach (var entry in _recentDocuments.Where(item => item.IsAvailable))
            _missingRecentToastShown.Remove(entry.FilePath);

        var missing = _recentDocuments.FirstOrDefault(entry =>
            !entry.IsAvailable && _missingRecentToastShown.Add(entry.FilePath));
        if (missing == null) return;

        var path = missing.FilePath;
        StudioDialogService.ShowToast(this,
            $"File not found — it may have been moved or deleted: {missing.DisplayName}",
            StudioNotificationKind.Warning, "Remove from Recent",
            () => RemoveRecentDocument(path), TimeSpan.FromSeconds(9));
    }

    private void ShowMissingRecentFile(string path)
    {
        var entry = _recentDocuments.FirstOrDefault(item =>
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            StudioDialogService.ShowToast(this,
                "File not found — it may have been moved or deleted.",
                StudioNotificationKind.Warning);
            return;
        }

        entry.RefreshFileMetadata();
        StudioDialogService.ShowToast(this,
            $"File not found — it may have been moved or deleted: {entry.DisplayName}",
            StudioNotificationKind.Warning, "Remove from Recent",
            () => RemoveRecentDocument(entry.FilePath), TimeSpan.FromSeconds(9));
    }

    private void RemoveRecentDocument(string path)
    {
        var existing = _recentDocuments.FirstOrDefault(item =>
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) _recentDocuments.Remove(existing);
        _missingRecentToastShown.Remove(path);
        RefreshHomeRecentDocuments();
        SaveWorkspaceState();
    }

    private void OpenRecentDocument(WorkspaceDocumentEntry entry)
    {
        if (!File.Exists(entry.FilePath))
        {
            ShowMissingRecentFile(entry.FilePath);
            return;
        }
        OpenPdfInTab(entry.FilePath);
    }

    private void RecentDocumentCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsWithinRecentActionButton(e.OriginalSource as DependencyObject))
            return;
        if (sender is not Border { Tag: WorkspaceDocumentEntry entry })
            return;

        foreach (var recent in _recentDocuments)
            recent.IsSelected = string.Equals(recent.FilePath, entry.FilePath, StringComparison.OrdinalIgnoreCase);

        if (e.ClickCount >= 2)
        {
            e.Handled = true;
            OpenRecentDocument(entry);
        }
    }

    private static bool IsWithinRecentActionButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ButtonBase) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void RecentOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkspaceDocumentEntry entry })
            OpenRecentDocument(entry);
        e.Handled = true;
    }

    private void RecentBookmark_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: WorkspaceDocumentEntry entry }) return;
        if (!File.Exists(entry.FilePath))
        {
            ShowMissingRecentFile(entry.FilePath);
            return;
        }

        var existing = _bookmarks.FirstOrDefault(item =>
            string.Equals(item.FilePath, entry.FilePath, StringComparison.OrdinalIgnoreCase));
        if (existing != null) _bookmarks.Remove(existing);
        else _bookmarks.Insert(0, new WorkspaceDocumentEntry(entry.FilePath, entry.PageCount, DateTime.UtcNow, true));

        entry.IsBookmarked = existing == null;
        SaveWorkspaceState();
        RefreshHomeRecentDocuments();
    }

    private void RecentRemove_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: WorkspaceDocumentEntry entry }) return;
        RemoveRecentDocument(entry.FilePath);
        StudioDialogService.ShowToast(this,
            $"Removed {entry.DisplayName} from Recent. The PDF file was not deleted.",
            StudioNotificationKind.Success);
    }

    private void AddBookmark(string path)
    {
        if (!File.Exists(path))
            return;

        var exists = _bookmarks.Any(item =>
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));

        if (!exists)
        {
            _bookmarks.Insert(0, new WorkspaceDocumentEntry(path));
            SaveWorkspaceState();
        }

        DocumentStatusText.Text = exists
            ? "This PDF is already bookmarked"
            : $"Bookmarked {Path.GetFileName(path)}";
    }

    private void LoadWorkspaceState()
    {
        try
        {
            if (!File.Exists(WorkspaceDataPath))
                return;

            var json = File.ReadAllText(WorkspaceDataPath);
            var state = JsonSerializer.Deserialize<WorkspaceState>(json);

            if (state == null)
                return;

            IEnumerable<WorkspaceRecentFile> recentEntries = state.RecentDocuments is { Count: > 0 } savedRecent
                ? savedRecent
                : state.RecentFiles.Select(path => new WorkspaceRecentFile { FilePath = path }).ToList();
            foreach (var recent in recentEntries.Where(item => !string.IsNullOrWhiteSpace(item.FilePath))
                         .DistinctBy(item => item.FilePath, StringComparer.OrdinalIgnoreCase)
                         .Take(ThemeManager.RecentDocumentsLimit))
            {
                _recentDocuments.Add(new WorkspaceDocumentEntry(recent.FilePath, recent.PageCount,
                    recent.LastOpenedUtc, false));
            }

            foreach (var path in state.Bookmarks.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
                _bookmarks.Add(new WorkspaceDocumentEntry(path, 0, DateTime.UtcNow, true));

            foreach (var recent in _recentDocuments)
            {
                recent.IsBookmarked = _bookmarks.Any(item =>
                    string.Equals(item.FilePath, recent.FilePath, StringComparison.OrdinalIgnoreCase));
                recent.RefreshFileMetadata();
            }
            RefreshHomeRecentDocuments();
        }
        catch
        {
            // A damaged local workspace history file must not stop PPS from starting.
        }
    }

    private void SaveWorkspaceState()
    {
        try
        {
            Directory.CreateDirectory(WorkspaceDataDirectory);

            var state = new WorkspaceState
            {
                RecentFiles = _recentDocuments.Select(item => item.FilePath).ToList(),
                RecentDocuments = _recentDocuments.Select(item => new WorkspaceRecentFile
                {
                    FilePath = item.FilePath,
                    PageCount = item.PageCount,
                    LastOpenedUtc = item.LastOpenedUtc
                }).ToList(),
                Bookmarks = _bookmarks.Select(item => item.FilePath).ToList()
            };

            var temporaryPath = WorkspaceDataPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state, new JsonSerializerOptions
            {
                WriteIndented = true
            }));

            File.Move(temporaryPath, WorkspaceDataPath, true);
        }
        catch
        {
            // History and bookmarks are convenience data; the PDF itself stays untouched.
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IsTextInputFocused())
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        if (e.Key == Key.O)
        {
            OpenPdf_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.P && ActiveDocumentView is { } printView)
        {
            printView.ShowPrintPreview();
            e.Handled = true;
        }
        else if (e.Key == Key.F && ActiveDocumentView is { } searchView)
        {
            searchView.FocusSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.W &&
                 DocumentTabs.SelectedItem is TabItem selectedTab &&
                 selectedTab.Content is PdfDocumentView)
        {
            CloseDocumentTab(selectedTab);
            e.Handled = true;
        }
        else if (e.Key == Key.S && ActiveDocumentView is { } documentView)
        {
            documentView.SaveChanges();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && DocumentTabs.Items.Count > 0)
        {
            var documentTabs = DocumentTabs.Items.OfType<TabItem>().ToList();
            var currentSelectedTab = DocumentTabs.SelectedItem as TabItem;
            var currentIndex = currentSelectedTab == null ? -1 : documentTabs.IndexOf(currentSelectedTab);
            var nextIndex = currentIndex < 0 ? 0 : (currentIndex + 1) % documentTabs.Count;
            DocumentTabs.SelectedItem = documentTabs[nextIndex];
            e.Handled = true;
        }
    }

    private static bool IsTextInputFocused()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        while (focused != null)
        {
            if (focused is TextBoxBase or PasswordBox)
                return true;

            if (focused is ComboBox comboBox && comboBox.IsEditable)
                return true;

            focused = VisualTreeHelper.GetParent(focused);
        }

        return false;
    }

    private void ViewTermsAndConditions_Click(object sender, RoutedEventArgs e)
    {
        var termsWindow = new TermsAgreementWindow(requireAcceptance: false)
        {
            Owner = this
        };

        termsWindow.ShowDialog();
    }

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
