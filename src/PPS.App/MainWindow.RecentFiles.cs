using Microsoft.Win32;
using PPS.App.Themes;
using System.Collections.Generic;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Diagnostics;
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



    private void HomeRecentList_Click(object sender, RoutedEventArgs e)
    {
        _isHomeRecentGridView = false;
        RefreshHomeRecentDocuments();
    }

    private void HomeRecentGrid_Click(object sender, RoutedEventArgs e)
    {
        _isHomeRecentGridView = true;
        RefreshHomeRecentDocuments();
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
        HomeRecentDocumentsItemsControl.Visibility =
            hasRecentDocuments && !_isHomeRecentGridView ? Visibility.Visible : Visibility.Collapsed;
        HomeRecentGridItemsControl.Visibility =
            hasRecentDocuments && _isHomeRecentGridView ? Visibility.Visible : Visibility.Collapsed;
        HomeRecentListButton.Style = (Style)FindResource(
            _isHomeRecentGridView ? "RecentViewToggleButtonStyle" : "RecentViewToggleActiveButtonStyle");
        HomeRecentGridButton.Style = (Style)FindResource(
            _isHomeRecentGridView ? "RecentViewToggleActiveButtonStyle" : "RecentViewToggleButtonStyle");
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



    private void RecentReveal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WorkspaceDocumentEntry entry })
            return;

        if (!File.Exists(entry.FilePath))
        {
            ShowMissingRecentFile(entry.FilePath);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{entry.FilePath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StudioDialogService.ShowToast(this,
                $"File Explorer could not reveal this PDF: {ex.Message}",
                StudioNotificationKind.Warning);
        }
        e.Handled = true;
    }

    private void RecentOrganise_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WorkspaceDocumentEntry entry })
            return;

        if (!File.Exists(entry.FilePath))
        {
            ShowMissingRecentFile(entry.FilePath);
            return;
        }

        OpenPdfInTab(entry.FilePath);
        var tab = DocumentTabs.Items.OfType<TabItem>().FirstOrDefault(item =>
            string.Equals(item.Tag as string, entry.FilePath, StringComparison.OrdinalIgnoreCase));
        if (tab is not null)
        {
            DocumentTabs.SelectedItem = tab;
            OpenPageOrganizer(tab);
        }
        e.Handled = true;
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


}
