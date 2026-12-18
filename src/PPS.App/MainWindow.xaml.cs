using Microsoft.Win32;
using PPS.App.Themes;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PPS.App;

namespace PPS.App;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<WorkspaceDocumentEntry> _recentDocuments = [];
    private readonly ObservableCollection<WorkspaceDocumentEntry> _bookmarks = [];

    private static readonly string WorkspaceDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Data");

    private static readonly string WorkspaceDataPath =
        Path.Combine(WorkspaceDataDirectory, "workspace.json");

    public MainWindow()
    {
        InitializeComponent();

        RecentDocumentsListBox.ItemsSource = _recentDocuments;
        BookmarksListBox.ItemsSource = _bookmarks;

        LoadWorkspaceState();
        UpdateThemeButton();
        WorkspaceTabs.SelectedItem = HomeTab;
    }

    private PdfDocumentView? ActiveDocumentView =>
        (WorkspaceTabs.SelectedItem as TabItem)?.Content as PdfDocumentView;

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Toggle();
        UpdateThemeButton();
    }

    private void UpdateThemeButton()
    {
        ThemeButton.Content = ThemeManager.IsDark
            ? "Light theme"
            : "Dark theme";
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceTabs.SelectedItem = HomeTab;
        DocumentStatusText.Text = "Home · Offline workspace";
    }

    private void RecentDocuments_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceTabs.SelectedItem = RecentTab;
        DocumentStatusText.Text = "Recent documents on this device";
    }

    private void Bookmarks_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceTabs.SelectedItem = BookmarksTab;
        DocumentStatusText.Text = "Your bookmarked PDFs";
    }

    private void OrganisePages_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceTabs.SelectedItem = OrganiseTab;
        DocumentStatusText.Text = "Organise Pages · Page management tools are in development";
    }

    private TabItem? GetMostRecentlyOpenedDocumentTab()
    {
        foreach (var recent in _recentDocuments)
        {
            var matchingTab = WorkspaceTabs.Items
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
        var tab = ActiveDocumentView != null
            ? WorkspaceTabs.SelectedItem as TabItem
            : GetMostRecentlyOpenedDocumentTab();

        if (tab != null)
            WorkspaceTabs.SelectedItem = tab;
        else
            OpenPdf_Click(this, new RoutedEventArgs());

        e.Handled = true;
    }

    private void EditorCard_Click(object sender, MouseButtonEventArgs e)
    {
        var tab = ActiveDocumentView != null
            ? WorkspaceTabs.SelectedItem as TabItem
            : GetMostRecentlyOpenedDocumentTab();

        if (tab != null)
        {
            WorkspaceTabs.SelectedItem = tab;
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
        WorkspaceTabs.SelectedItem = OrganiseTab;
        DocumentStatusText.Text = "Organise Pages · Page management tools are in development";
        e.Handled = true;
    }

    private void PdfEditor_Click(object sender, RoutedEventArgs e)
    {
        var activeView = ActiveDocumentView;
        if (activeView == null)
        {
            MessageBox.Show(
                this,
                "Open a PDF first. The PDF Editor tools are available inside each document tab.",
                "PPS - PDF Editor",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        activeView.SetEditorMode();
        DocumentStatusText.Text = "PDF Editor · Highlight, mark, cover and save in the active document tab";
    }

    private void SignProtect_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceTabs.SelectedItem = SignProtectTab;
        DocumentStatusText.Text = "Sign & Protect · Planned module";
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

    private void OpenPdfInTab(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return;

        var fullPath = Path.GetFullPath(filePath);

        var existingTab = WorkspaceTabs.Items
            .OfType<TabItem>()
            .FirstOrDefault(tab =>
                string.Equals(tab.Tag as string, fullPath, StringComparison.OrdinalIgnoreCase));

        if (existingTab != null)
        {
            WorkspaceTabs.SelectedItem = existingTab;
            return;
        }

        var view = new PdfDocumentView(fullPath);
        var tab = new TabItem
        {
            Content = view,
            Tag = fullPath,
            Header = CreateDocumentTabHeader(Path.GetFileName(fullPath))
        };
        UpdateDocumentTabHeader(tab, Path.GetFileName(fullPath), false);

        view.BookmarkRequested += AddBookmark;
        view.DirtyChanged += (_, _) =>
            UpdateDocumentTabHeader(tab, Path.GetFileName(fullPath), view.IsDirty);

        WorkspaceTabs.Items.Add(tab);
        WorkspaceTabs.SelectedItem = tab;

        AddRecentDocument(fullPath);

        SelectedDocumentText.Text = Path.GetFileName(fullPath);
        SelectedDocumentText.ToolTip = fullPath;
        DocumentStatusText.Text = $"Opening {Path.GetFileName(fullPath)} · Offline";
    }

    private object CreateDocumentTabHeader(string displayName)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        panel.Children.Add(new TextBlock
        {
            Text = displayName,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 220,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        return panel;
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
            MaxWidth = 220,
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
            ToolTip = "Close document tab"
        };
        closeButton.Click += CloseDocumentTab_Click;
        panel.Children.Add(closeButton);

        tab.Header = panel;
    }

    private void CloseDocumentTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not TabItem tab)
            return;

        CloseDocumentTab(tab);
    }

    private void CloseDocumentTab(TabItem tab)
    {
        if (tab.Content is not PdfDocumentView view)
            return;

        if (view.IsDirty)
        {
            var answer = MessageBox.Show(
                this,
                "This document has unsaved marks. Close this tab and discard those unsaved marks?",
                "Close PDF tab",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
                return;
        }

        view.Dispose();
        WorkspaceTabs.Items.Remove(tab);

        if (WorkspaceTabs.SelectedItem == null)
            WorkspaceTabs.SelectedItem = HomeTab;

        DocumentStatusText.Text = "Ready · Offline workspace";
    }

    private void RecentDocumentsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RecentDocumentsListBox.SelectedItem is WorkspaceDocumentEntry entry)
            OpenPdfInTab(entry.FilePath);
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

        _recentDocuments.Insert(0, new WorkspaceDocumentEntry(path));

        while (_recentDocuments.Count > 30)
            _recentDocuments.RemoveAt(_recentDocuments.Count - 1);

        SaveWorkspaceState();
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

            foreach (var path in state.RecentFiles
                         .Where(File.Exists)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .Take(30))
            {
                _recentDocuments.Add(new WorkspaceDocumentEntry(path));
            }

            foreach (var path in state.Bookmarks
                         .Where(File.Exists)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                _bookmarks.Add(new WorkspaceDocumentEntry(path));
            }
        }
        catch
        {
            // A damaged workspace history file must not stop PPS from starting.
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
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        if (e.Key == Key.O)
        {
            OpenPdf_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.W &&
                 WorkspaceTabs.SelectedItem is TabItem selectedTab &&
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
        else if (e.Key == Key.Tab)
        {
            // Workspace pages are hidden tab containers; Ctrl+Tab cycles PDF documents only.
            var documentTabs = WorkspaceTabs.Items
                .OfType<TabItem>()
                .Where(tab => tab.Content is PdfDocumentView)
                .ToList();

            if (documentTabs.Count > 0)
            {
                var currentIndex = documentTabs.IndexOf(WorkspaceTabs.SelectedItem as TabItem);
                var nextIndex = currentIndex < 0 ? 0 : (currentIndex + 1) % documentTabs.Count;
                WorkspaceTabs.SelectedItem = documentTabs[nextIndex];
            }

            e.Handled = true;
        }
    }
}

public sealed class WorkspaceDocumentEntry
{
    public string FilePath { get; }
    public string DisplayName { get; }

    public WorkspaceDocumentEntry(string filePath)
    {
        FilePath = filePath;
        DisplayName = Path.GetFileName(filePath);
    }
}

public sealed class WorkspaceState
{
    public System.Collections.Generic.List<string> RecentFiles { get; set; } = [];
    public System.Collections.Generic.List<string> Bookmarks { get; set; } = [];
}
