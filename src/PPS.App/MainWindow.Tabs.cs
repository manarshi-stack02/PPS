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
using System.Windows.Shell;
using System.Security.Cryptography.X509Certificates;
using System.Globalization;
using PPS.PdfEngine;

namespace PPS.App;

public partial class MainWindow
{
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


    private void OpenPdfInTab(string filePath, int targetPageNumber = 1)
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
            if (existingTab.Content is PdfDocumentView existingView)
                NavigateToSnapshotPageWhenReady(existingView, targetPageNumber);
            return;
        }

        var view = new PdfDocumentView(fullPath);
        var tab = new TabItem
        {
            Content = view,
            Tag = fullPath
        };

        UpdateDocumentTabHeader(tab, Path.GetFileName(fullPath), false);

        view.SnapshotSourceRequested += (sourcePath, sourcePageNumber) =>
            OpenPdfInTab(sourcePath, sourcePageNumber);

        view.DocumentReady += (_, _) =>
        {
            UpdateRecentDocumentMetadata(view.FilePath, view.PageCount);
            if (DocumentTabs.SelectedItem == tab) UpdateSidebarContext(view);
            if (targetPageNumber > 1)
                _ = view.GoToPageAsync(targetPageNumber);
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


    private void NavigateToSnapshotPageWhenReady(PdfDocumentView view, int pageNumber)
    {
        if (pageNumber < 1)
            return;

        if (view.PageCount > 0)
        {
            _ = view.GoToPageAsync(pageNumber);
            return;
        }

        EventHandler? navigateWhenReady = null;
        navigateWhenReady = (_, _) =>
        {
            view.DocumentReady -= navigateWhenReady;
            _ = view.GoToPageAsync(pageNumber);
        };
        view.DocumentReady += navigateWhenReady;
    }


    private void UpdateDocumentTabHeader(TabItem tab, string displayName, bool isDirty)
    {
        WindowChrome.SetIsHitTestVisibleInChrome(tab, true);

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
        WindowChrome.SetIsHitTestVisibleInChrome(closeButton, true);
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
            WorkspaceTopBar.Visibility = Visibility.Visible;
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


}
