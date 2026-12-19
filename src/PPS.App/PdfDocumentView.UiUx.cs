using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PPS.PdfEngine;

namespace PPS.App;

public partial class PdfDocumentView
{
    public sealed class PageBookmarkEntry
    {
        public PageBookmarkEntry() { }
        public string FilePath { get; set; } = string.Empty;
        public int PageNumber { get; set; }
        public string Label { get; set; } = string.Empty;
    }

    private readonly List<PageBookmarkEntry> _pageBookmarks = new();
    private Border? _pageBookmarksPanel;
    private StackPanel? _pageBookmarkRows;
    private TabControl? _pageNavigationTabs;
    private TreeView? _documentOutlineTree;
    private IReadOnlyList<PdfOutlineEntry> _documentOutline = Array.Empty<PdfOutlineEntry>();

    private static readonly string PageBookmarksPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS", "Data", "page-bookmarks.json");

    private void InitializeFloatingToolOptions()
    {
        ConfigureFloatingToolOptions(HighlightOptionsPanel, "HIGHLIGHT");
        ConfigureFloatingToolOptions(PenOptionsPanel, "PEN");
        ConfigureFloatingToolOptions(CoverOptionsPanel, "COVER");
    }

    private void ConfigureFloatingToolOptions(Border panel, string heading)
    {
        Grid.SetRow(panel, 2);
        Panel.SetZIndex(panel, 12);
        panel.Width = 190;
        panel.MaxHeight = 520;
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        panel.VerticalAlignment = VerticalAlignment.Top;
        panel.Margin = new Thickness(12, 12, 0, 12);
        panel.Padding = new Thickness(9);
        panel.Background = new SolidColorBrush(Color.FromRgb(22, 36, 61));
        panel.BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
        panel.BorderThickness = new Thickness(1);
        panel.CornerRadius = new CornerRadius(10);
        panel.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 14,
            ShadowDepth = 3,
            Opacity = 0.24
        };

        var originalContent = panel.Child;
        panel.Child = null;
        var layout = new StackPanel { Orientation = Orientation.Vertical };
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 7) };
        var close = new Button
        {
            Content = "×",
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            FontSize = 16,
            Cursor = Cursors.Hand,
            ToolTip = "Close tool options"
        };
        close.Click += (_, _) => SetTool(EditorTool.Select);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = heading,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            VerticalAlignment = VerticalAlignment.Center
        });
        layout.Children.Add(header);

        if (originalContent is ScrollViewer scroll)
        {
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.MaxHeight = 450;
            scroll.Content = PrepareToolOptionsContent(scroll.Content);
            layout.Children.Add(scroll);
        }
        else
        {
            layout.Children.Add(PrepareToolOptionsContent(originalContent));
        }
        panel.Child = layout;
        panel.Visibility = Visibility.Collapsed;
    }

    private static UIElement PrepareToolOptionsContent(object? content)
    {
        if (content is StackPanel stack)
        {
            stack.Orientation = Orientation.Vertical;
            stack.HorizontalAlignment = HorizontalAlignment.Stretch;
            foreach (var child in stack.Children.OfType<FrameworkElement>())
            {
                child.Margin = new Thickness(0, 3, 0, 5);
                if (child is TextBlock text)
                    text.TextWrapping = TextWrapping.Wrap;
                if (child is Button button)
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (child is Border separator && separator.Width <= 1.1 && separator.Height > 4)
                {
                    separator.Width = double.NaN;
                    separator.Height = 1;
                    separator.Margin = new Thickness(0, 5, 0, 6);
                }
            }
            return stack;
        }
        return content as UIElement ?? new Border();
    }

    private void InitializePageBookmarks()
    {
        LoadPageBookmarksForDocument();

        var panel = new Border
        {
            Width = 318,
            MaxHeight = 560,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Color.FromRgb(22, 36, 61)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(35, 53, 84)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 14, 10),
            Visibility = Visibility.Collapsed,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 16,
                ShadowDepth = 3,
                Opacity = 0.28
            }
        };

        var outer = new DockPanel { LastChildFill = true };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var close = new Button
        {
            Content = "×",
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            FontSize = 17,
            Cursor = Cursors.Hand,
            ToolTip = "Close navigation panel"
        };
        close.Click += (_, _) => panel.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = "DOCUMENT NAVIGATION",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            VerticalAlignment = VerticalAlignment.Center
        });
        DockPanel.SetDock(header, Dock.Top);
        outer.Children.Add(header);

        _pageBookmarkRows = new StackPanel { Orientation = Orientation.Vertical };
        var pageBookmarksScroll = new ScrollViewer
        {
            Content = _pageBookmarkRows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 465
        };

        _documentOutlineTree = new TreeView
        {
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            MaxHeight = 465,
            Padding = new Thickness(2)
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_documentOutlineTree, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_documentOutlineTree, ScrollBarVisibility.Disabled);
        _documentOutlineTree.SelectedItemChanged += DocumentOutlineTree_SelectedItemChanged;

        _pageNavigationTabs = new TabControl
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Brushes.White,
            MinHeight = 160,
            MaxHeight = 485
        };
        _pageNavigationTabs.Items.Add(new TabItem
        {
            Header = "Page Bookmarks",
            Content = pageBookmarksScroll
        });
        _pageNavigationTabs.Items.Add(new TabItem
        {
            Header = "Document Outline",
            Content = _documentOutlineTree
        });

        outer.Children.Add(_pageNavigationTabs);
        panel.Child = outer;

        ReaderRootGrid.Children.Add(panel);
        Grid.SetRow(panel, 2);
        Panel.SetZIndex(panel, 20);
        _pageBookmarksPanel = panel;

        RefreshPageBookmarkRows();
        RefreshDocumentOutlineRows();
        UpdatePageBookmarkButton();
    }

    private void DocumentOutlineTree_SelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is TreeViewItem { Tag: PdfOutlineEntry entry } &&
            entry.PageNumber >= 1 &&
            entry.PageNumber <= PageCount)
        {
            _ = NavigateToPageAsync(entry.PageNumber);
        }
    }

    private TreeViewItem CreateOutlineTreeItem(PdfOutlineEntry entry)
    {
        var suffix = entry.PageNumber > 0 ? $"  ·  p. {entry.PageNumber}" : string.Empty;
        var node = new TreeViewItem
        {
            Header = new TextBlock
            {
                Text = entry.Title + suffix,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            },
            Tag = entry,
            IsExpanded = false,
            Padding = new Thickness(3, 4, 3, 4),
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = entry.PageNumber > 0 ? Cursors.Hand : Cursors.Arrow,
            ToolTip = entry.PageNumber > 0 ? $"Jump to page {entry.PageNumber}" : entry.Title
        };

        foreach (var child in entry.Children)
            node.Items.Add(CreateOutlineTreeItem(child));

        return node;
    }

    private void RefreshDocumentOutlineRows()
    {
        if (_documentOutlineTree == null)
            return;

        _documentOutlineTree.Items.Clear();

        if (_documentOutline.Count == 0)
        {
            _documentOutlineTree.Items.Add(new TextBlock
            {
                Text = "This PDF does not contain an embedded table of contents.",
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 10, 6, 6)
            });
            return;
        }

        foreach (var entry in _documentOutline)
            _documentOutlineTree.Items.Add(CreateOutlineTreeItem(entry));
    }

    public void SetDocumentOutline(IReadOnlyList<PdfOutlineEntry> entries)
    {
        _documentOutline = entries ?? Array.Empty<PdfOutlineEntry>();
        RefreshDocumentOutlineRows();

        if (DocumentOutlineButton != null)
        {
            DocumentOutlineButton.IsEnabled = _documentOutline.Count > 0;
            DocumentOutlineButton.ToolTip = _documentOutline.Count > 0
                ? $"Show embedded PDF contents ({CountOutlineEntries(_documentOutline)} entries)"
                : "This PDF has no embedded outline";
        }
    }

    private static int CountOutlineEntries(IReadOnlyList<PdfOutlineEntry> entries) =>
        entries.Sum(entry => 1 + CountOutlineEntries(entry.Children));

    private void ShowDocumentOutlinePanel()
    {
        if (_pageBookmarksPanel == null || _pageNavigationTabs == null)
            return;

        _pageBookmarksPanel.Visibility = Visibility.Visible;
        _pageNavigationTabs.SelectedIndex = 1;
        RefreshDocumentOutlineRows();
    }

    private void LoadPageBookmarksForDocument()
    {
        _pageBookmarks.Clear();
        try
        {
            if (!File.Exists(PageBookmarksPath))
                return;
            var saved = JsonSerializer.Deserialize<List<PageBookmarkEntry>>(
                File.ReadAllText(PageBookmarksPath)) ?? new List<PageBookmarkEntry>();
            foreach (var item in saved
                .Where(x => string.Equals(x.FilePath, FilePath, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.PageNumber))
                _pageBookmarks.Add(item);
        }
        catch
        {
            // Page bookmark metadata is optional and must not block opening a PDF.
        }
    }

    private void SavePageBookmarks()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PageBookmarksPath)!);
            var all = new List<PageBookmarkEntry>();
            if (File.Exists(PageBookmarksPath))
            {
                try
                {
                    all = JsonSerializer.Deserialize<List<PageBookmarkEntry>>(
                        File.ReadAllText(PageBookmarksPath)) ?? new List<PageBookmarkEntry>();
                }
                catch
                {
                    all = new List<PageBookmarkEntry>();
                }
            }
            all.RemoveAll(x => string.Equals(x.FilePath, FilePath, StringComparison.OrdinalIgnoreCase));
            all.AddRange(_pageBookmarks);
            var temporary = PageBookmarksPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(all, new JsonSerializerOptions
            {
                WriteIndented = true
            }));
            File.Move(temporary, PageBookmarksPath, true);
        }
        catch
        {
            ReaderStatusText.Text = "Page bookmarks could not be saved locally.";
        }
    }

    private void ToggleCurrentPageBookmark()
    {
        if (_session == null || PageCount <= 0)
        {
            ReaderStatusText.Text = "Open a PDF page before adding a page bookmark.";
            return;
        }
        var existing = _pageBookmarks.FirstOrDefault(x => x.PageNumber == _currentPage);
        if (existing != null)
        {
            _pageBookmarks.Remove(existing);
            ReaderStatusText.Text = $"Removed bookmark for page {_currentPage}.";
        }
        else
        {
            _pageBookmarks.Add(new PageBookmarkEntry
            {
                FilePath = FilePath,
                PageNumber = _currentPage,
                Label = string.Empty
            });
            ReaderStatusText.Text = $"Bookmarked page {_currentPage}.";
        }
        SavePageBookmarks();
        RefreshPageBookmarkRows();
        UpdatePageBookmarkButton();
    }

    private void PageBookmarks_Click(object sender, RoutedEventArgs e)
    {
        if (_pageBookmarksPanel == null)
            return;

        var wasVisible = _pageBookmarksPanel.Visibility == Visibility.Visible;
        _pageBookmarksPanel.Visibility = wasVisible
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (!wasVisible && _pageNavigationTabs != null)
            _pageNavigationTabs.SelectedIndex = 0;

        RefreshPageBookmarkRows();
    }

    private void DocumentOutline_Click(object sender, RoutedEventArgs e) =>
        ShowDocumentOutlinePanel();

    private void RefreshPageBookmarkRows()
    {
        if (_pageBookmarkRows == null)
            return;
        _pageBookmarkRows.Children.Clear();
        if (_pageBookmarks.Count == 0)
        {
            _pageBookmarkRows.Children.Add(new TextBlock
            {
                Text = "No page bookmarks yet. Use the bookmark icon to save this page.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(2, 4, 2, 8)
            });
            return;
        }

        foreach (var entry in _pageBookmarks.OrderBy(x => x.PageNumber))
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });

            var jump = new Button
            {
                Content = $"Page {entry.PageNumber}",
                Padding = new Thickness(3, 5, 3, 5),
                Background = new SolidColorBrush(Color.FromRgb(26, 43, 71)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                Foreground = Brushes.White,
                FontSize = 10,
                Cursor = Cursors.Hand,
                ToolTip = "Jump to this page"
            };
            jump.Click += async (_, _) => await NavigateToPageAsync(entry.PageNumber);
            row.Children.Add(jump);

            var note = new TextBox
            {
                Text = entry.Label,
                Margin = new Thickness(5, 0, 5, 0),
                Padding = new Thickness(5, 4, 5, 4),
                Background = new SolidColorBrush(Color.FromRgb(26, 43, 71)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                Foreground = Brushes.White,
                CaretBrush = new SolidColorBrush(Color.FromRgb(242, 92, 67)),
                FontSize = 10,
                ToolTip = "Optional custom label or note"
            };
            note.LostKeyboardFocus += (_, _) =>
            {
                entry.Label = note.Text.Trim();
                SavePageBookmarks();
            };
            Grid.SetColumn(note, 1);
            row.Children.Add(note);

            var deleteIcon = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("IconTrash"),
                Width = 13,
                Height = 13,
                Stretch = Stretch.Uniform,
                Stroke = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent
            };
            var remove = new Button
            {
                Content = deleteIcon,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Delete page bookmark"
            };
            remove.Click += (_, _) =>
            {
                _pageBookmarks.Remove(entry);
                SavePageBookmarks();
                RefreshPageBookmarkRows();
                UpdatePageBookmarkButton();
            };
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            _pageBookmarkRows.Children.Add(row);
        }
    }

    private void UpdatePageBookmarkButton()
    {
        if (BookmarkIcon == null || BookmarkButton == null || PageBookmarksButton == null)
            return;
        var isBookmarked = _pageBookmarks.Any(x => x.PageNumber == _currentPage);
        var crimson = new SolidColorBrush(Color.FromRgb(209, 37, 52));
        BookmarkIcon.Stroke = isBookmarked ? crimson : (Brush)FindResource("TextPrimaryBrush");
        BookmarkIcon.Fill = isBookmarked ? crimson : Brushes.Transparent;
        BookmarkButton.ToolTip = isBookmarked
            ? $"Remove page {_currentPage} bookmark"
            : $"Bookmark page {_currentPage}";
        PageBookmarksButton.ToolTip = _pageBookmarks.Count == 0
            ? "Page bookmarks"
            : $"Page bookmarks ({_pageBookmarks.Count})";
    }

    private void PageNumberInput_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(character => !char.IsDigit(character));
    }

    private void PageNumberInput_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!PageNumberInput.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            PageNumberInput.Focus();
            PageNumberInput.SelectAll();
        }
    }

    private void PageNumberInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        PageNumberInput.SelectAll();
        PageNumberInput.BorderBrush = new SolidColorBrush(Color.FromRgb(242, 92, 67));
    }

    private void PageNumberInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        PageNumberInput.BorderBrush = Brushes.Transparent;
        _ = CommitPageNumberAsync();
    }

    private async void PageNumberInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await CommitPageNumberAsync();
            Keyboard.ClearFocus();
        }
        else if (e.Key == Key.Escape)
        {
            PageNumberInput.Text = _currentPage.ToString();
            e.Handled = true;
            Keyboard.ClearFocus();
        }
    }

    private async System.Threading.Tasks.Task CommitPageNumberAsync()
    {
        if (_session == null || _isBusy || PageCount <= 0)
        {
            PageNumberInput.Text = PageCount > 0 ? _currentPage.ToString() : string.Empty;
            return;
        }
        if (!int.TryParse(PageNumberInput.Text, out var requested))
            requested = _currentPage;
        requested = Math.Clamp(requested, 1, _session.PageCount);
        PageNumberInput.Text = requested.ToString();
        if (requested != _currentPage)
            await NavigateToPageAsync(requested);
    }
}
