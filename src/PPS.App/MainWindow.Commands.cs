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

public partial class MainWindow
{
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
        ProfessionalToolsNavButton.Style = normalStyle;
    }


    private void Home_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Home");

    private void RecentDocuments_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Recent");

    private void Bookmarks_Click(object sender, RoutedEventArgs e) => ShowWorkspacePage("Bookmarks");

    private void OrganisePages_Click(object sender, RoutedEventArgs e)
    {
        var preferredTab = DocumentTabs.SelectedItem as TabItem;
        ShowWorkspacePage("Organise Pages");
        OpenPageOrganizer(preferredTab);
    }

    private void OpenPageOrganizer_Click(object sender, RoutedEventArgs e)
    {
        OpenPageOrganizer();
    }

    private void OpenPageOrganizer(TabItem? preferredTab = null)
    {
        var existingTab = preferredTab ?? DocumentTabs.SelectedItem as TabItem ?? GetMostRecentlyOpenedDocumentTab();
        var existingView = existingTab?.Content as PdfDocumentView;
        string documentPath;

        if (existingView is not null)
        {
            if (existingView.IsDirty)
            {
                StudioDialogService.ShowToast(this,
                    "Save the open PDF's unsaved annotations or form edits before opening Page Organiser.",
                    StudioNotificationKind.Warning);
                return;
            }

            documentPath = existingView.FilePath;
            if (existingTab is not null)
            {
                CloseDocumentTab(existingTab);
                // Closing the last active tab navigates MainWindow back to Home.
                // Keep the Organise Pages workspace visible behind the modal tool.
                ShowWorkspacePage("Organise Pages");
            }
        }
        else
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a PDF to organise",
                Filter = "PDF documents (*.pdf)|*.pdf",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(this) != true)
                return;

            documentPath = dialog.FileName;
        }

        var organiser = new PdfPageOrganizerWindow(documentPath) { Owner = this };
        organiser.ShowDialog();

        if (File.Exists(organiser.CurrentDocumentPath))
            OpenPdfInTab(organiser.CurrentDocumentPath);
    }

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


    private void ProfessionalTools_Click(object sender, RoutedEventArgs e)
    {
        var window = new PdfProfessionalToolsWindow { Owner = this };
        window.ShowDialog();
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
        SidebarSurface.SetResourceReference(Border.BackgroundProperty, "SidebarBgBrush");
        SidebarSurface.Opacity = 1;
        SidebarWidthColumn.MinWidth = 72;
        SidebarWidthColumn.MaxWidth = 248;
        SidebarWidthColumn.Width = new GridLength(collapsed ? 72 : 248);
        SidebarNavigationPanel.Visibility = Visibility.Visible;
        SidebarUtilityPanel.Visibility = Visibility.Visible;
        SidebarUtilityButtons.Visibility = Visibility.Visible;
        SidebarDropZone.Visibility = Visibility.Visible;
        SidebarDropPath.Visibility = Visibility.Visible;
        SidebarCollapsedLogo.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarBrandPanel.Visibility = Visibility.Visible;
        SidebarExpandedLogo.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarCollapsedLogo.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarBrandPanel.Padding = new Thickness(0);
        // Preserve the brand row height while giving the emblem more clearance below the title bar.
        SidebarBrandPanel.Margin = collapsed
            ? new Thickness(4, 18, 4, 8)
            : new Thickness(12, 18, 12, 26);
        SidebarNavigationPanel.Margin = collapsed ? new Thickness(10, 0, 10, 0) : new Thickness(17, 0, 17, 0);
        SidebarWorkspaceLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarToolsLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarContextInfoPanel.Visibility = collapsed || ActiveDocumentView == null
            ? Visibility.Collapsed : Visibility.Visible;
        SidebarDropZone.Width = collapsed ? 30 : double.NaN;
        SidebarDropZone.Height = collapsed ? 30 : double.NaN;
        SidebarDropZone.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        SidebarUtilityPanel.Margin = collapsed ? new Thickness(2, 2, 2, 4) : new Thickness(12, 8, 12, 12);
        SidebarDropZone.Padding = collapsed ? new Thickness(0) : new Thickness(10);
        SidebarDropZone.MinHeight = collapsed ? 30 : 48;
        SidebarDropZone.Margin = collapsed
            ? new Thickness(0, 0, 0, 4)
            : new Thickness(0, 0, 0, 12);
        SidebarDropText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarDropPath.Data = (Geometry)FindResource(collapsed ? "IconPlus" : "IconUpload");
        SidebarDropOutline.Visibility = Visibility.Visible;
        SidebarDropPath.Opacity = 1;
        SidebarDropPath.Width = collapsed ? 16 : 17;
        SidebarDropPath.Height = collapsed ? 16 : 17;
        SidebarUtilityDivider.Margin = collapsed ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 0, 8);
        // Keep all three utility controls in one compact row so none are pushed below the taskbar.
        SidebarUtilityButtons.Orientation = Orientation.Horizontal;
        SidebarUtilityButtons.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var utilityButton in SidebarUtilityButtons.Children.OfType<Button>())
        {
            utilityButton.Visibility = Visibility.Visible;
            utilityButton.Opacity = 1;
            utilityButton.MinWidth = collapsed ? 22 : 32;
            utilityButton.MinHeight = collapsed ? 22 : 32;
            utilityButton.Width = collapsed ? 22 : 32;
            utilityButton.Height = collapsed ? 22 : 32;
            utilityButton.Margin = collapsed ? new Thickness(0) : new Thickness(1, 0, 1, 0);
            utilityButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            utilityButton.VerticalContentAlignment = VerticalAlignment.Center;
            if (utilityButton.Content is System.Windows.Shapes.Path utilityIcon)
            {
                utilityIcon.Visibility = Visibility.Visible;
                utilityIcon.Opacity = 1;
                utilityIcon.Width = collapsed ? 14 : 17;
                utilityIcon.Height = collapsed ? 14 : 17;
            }
        }
        SidebarToggleButton.ToolTip = collapsed ? "Expand sidebar" : "Collapse sidebar";

        var navButtons = new[] { HomeNavButton, RecentNavButton, BookmarksNavButton,
            OrganiseNavButton, PdfEditorNavButton, SignProtectNavButton, ProfessionalToolsNavButton };
        foreach (var button in navButtons)
        {
            button.Visibility = Visibility.Visible;
            button.Opacity = 1;
            // A 64-DIP rail leaves 43 DIPs after the divider and 10-DIP side margins.
            // A 42-DIP control stays centred without touching either rail edge.
            button.MinWidth = collapsed ? 42 : 0;
            button.MinHeight = 42;
            button.Width = collapsed ? 42 : double.NaN;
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
                path.Width = collapsed ? 18 : 16;
                path.Height = collapsed ? 18 : 16;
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
        SidebarDropOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
            isHover ? "AccentHoverBrush" : "SidebarLogoBorderBrush");
        SidebarDropZone.SetResourceReference(Border.BackgroundProperty,
            isHover ? "DropZoneHoverBrush" : "SidebarDropZoneBackgroundBrush");
        SidebarDropPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
            isHover ? "AccentHoverBrush" : "SidebarIconBrush");
        SidebarDropText.SetResourceReference(TextBlock.ForegroundProperty,
            isHover ? "AccentHoverBrush" : "SidebarIconBrush");
    }


    private void MainWindow_PreviewDragOver(object sender, DragEventArgs e)
    {
        var paths = GetDroppedPdfPaths(e);
        var accepted = paths.Length > 0;
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        SetSidebarDropVisual(accepted && SidebarDropZone.IsMouseOver);
        SetHomeDropVisual(accepted && (HomeHeroDropZone.IsMouseOver || HomeRecentEmptyState.IsMouseOver));
        e.Handled = true;
    }


    private void MainWindow_PreviewDrop(object sender, DragEventArgs e)
    {
        var paths = GetDroppedPdfPaths(e);
        SetSidebarDropVisual(false);
        SetHomeDropVisual(false);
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



    private void SetHomeDropVisual(bool isHover)
    {
        var backgroundKey = isHover ? "DropZoneHoverBrush" : "DropZoneBgBrush";
        var borderKey = isHover ? "AccentHoverBrush" : "DropZoneBorderBrush";

        HomeHeroDropZone.SetResourceReference(Control.BackgroundProperty, backgroundKey);
        HomeHeroDropZone.SetResourceReference(Control.BorderBrushProperty, borderKey);
        HomeRecentEmptyState.SetResourceReference(Control.BackgroundProperty, backgroundKey);
        HomeRecentEmptyState.SetResourceReference(Control.BorderBrushProperty, borderKey);
    }


    private static string[] GetDroppedPdfPaths(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];
        return paths.Where(path => !string.IsNullOrWhiteSpace(path) &&
                string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(path)).ToArray();
    }


    private void ReaderCard_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetMostRecentlyOpenedDocumentTab();
        if (tab != null)
            DocumentTabs.SelectedItem = tab;
        else
            OpenPdf_Click(this, new RoutedEventArgs());

        e.Handled = true;
    }


    private void EditorCard_Click(object sender, RoutedEventArgs e)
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


    private void ManagePagesCard_Click(object sender, RoutedEventArgs e)
    {
        var preferredTab = DocumentTabs.SelectedItem as TabItem;
        ShowWorkspacePage("Organise Pages");
        OpenPageOrganizer(preferredTab);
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
