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
using System.Windows.Media.Animation;
using PPS.App.Controls;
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
        ConfigureFloatingToolOptions(HighlightOptionsPanel);
        ConfigureFloatingToolOptions(PenOptionsPanel);
        ConfigureFloatingToolOptions(CoverOptionsPanel);

        HighlightColorSpectrum.PresetColors = new[]
        {
            Color.FromRgb(255, 245, 72),
            Color.FromRgb(105, 220, 112),
            Color.FromRgb(255, 164, 64),
            Color.FromRgb(255, 105, 173),
            Color.FromRgb(86, 160, 255),
            Color.FromRgb(181, 132, 255)
        };
        HighlightColorSpectrum.ShowEyedropper = false;
        HighlightColorSpectrum.SelectedColor = _highlightColor;
        HighlightColorSpectrum.SelectedColorChanged += HighlightSpectrum_SelectedColorChanged;

        PenColorSpectrum.PresetColors = new[]
        {
            Color.FromRgb(209, 37, 52),
            Color.FromRgb(242, 92, 67),
            Color.FromRgb(15, 27, 47),
            Color.FromRgb(59, 130, 246),
            Color.FromRgb(34, 197, 94),
            Color.FromRgb(255, 255, 255)
        };
        PenColorSpectrum.ShowEyedropper = true;
        PenColorSpectrum.SelectedColor = _penColor;
        PenColorSpectrum.SelectedColorChanged += PenSpectrum_SelectedColorChanged;

        CoverColorSpectrum.PresetColors = new[]
        {
            Color.FromRgb(255, 255, 255),
            Color.FromRgb(15, 27, 47),
            Color.FromRgb(209, 37, 52),
            Color.FromRgb(242, 92, 67),
            Color.FromRgb(148, 163, 184),
            Color.FromRgb(0, 0, 0)
        };
        CoverColorSpectrum.ShowEyedropper = true;
        CoverColorSpectrum.SelectedColor = _coverFillColor;
        CoverColorSpectrum.SelectedColorChanged += CoverSpectrum_SelectedColorChanged;

        HighlightOpacitySlider.Value = _highlightOpacityPercent;
        HighlightOpacityText.Text = $"{_highlightOpacityPercent:0}%";
        PenWidthText.Text = $"{PenWidthSlider.Value:0.0} pt";
        UpdatePenWidthPreview();

        ConfigureViewerFloatingPanels();
    }

    private void ConfigureFloatingToolOptions(Border panel)
    {
        Grid.SetRow(panel, 2);
        Panel.SetZIndex(panel, 38);
        panel.Width = 248;
        panel.MaxHeight = 650;
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        panel.VerticalAlignment = VerticalAlignment.Top;
        panel.Margin = new Thickness(16, 74, 0, 12);
        panel.Padding = new Thickness(12);
        panel.CornerRadius = new CornerRadius(16);
        panel.SetResourceReference(Border.BackgroundProperty, "FloatingGlassBgBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "FloatingGlassBorderBrush");
        panel.SetResourceReference(Border.EffectProperty, "PdfPageShadowEffect");
        panel.BorderThickness = new Thickness(1);
        panel.Visibility = Visibility.Collapsed;
        panel.Opacity = 0;
        panel.RenderTransform = new TranslateTransform(-18, 0);
    }

    private void ConfigureViewerFloatingPanels()
    {
        TextExtractionPanel.Width = 310;
        TextExtractionPanel.MaxHeight = 680;
        TextExtractionPanel.HorizontalAlignment = HorizontalAlignment.Right;
        TextExtractionPanel.VerticalAlignment = VerticalAlignment.Stretch;
        TextExtractionPanel.Margin = new Thickness(0, 74, 16, 16);
        TextExtractionPanel.Padding = new Thickness(14);
        TextExtractionPanel.CornerRadius = new CornerRadius(16);
        TextExtractionPanel.SetResourceReference(Border.BackgroundProperty, "FloatingGlassBgBrush");
        TextExtractionPanel.SetResourceReference(Border.BorderBrushProperty, "FloatingGlassBorderBrush");
        TextExtractionPanel.SetResourceReference(Border.EffectProperty, "PdfPageShadowEffect");
        TextExtractionPanel.BorderThickness = new Thickness(1);
        TextExtractionPanel.RenderTransform = new TranslateTransform(34, 0);
        TextExtractionPanel.Opacity = 0;
        Panel.SetZIndex(TextExtractionPanel, 70);

        SearchPanel.SetResourceReference(Border.BackgroundProperty, "FloatingGlassBgBrush");
        SearchPanel.SetResourceReference(Border.BorderBrushProperty, "FloatingGlassBorderBrush");
        SearchPanel.SetResourceReference(Border.EffectProperty, "PdfPageShadowEffect");

        SnapshotLibraryPanel.Opacity = 0;
        SnapshotLibraryPanel.RenderTransform = new TranslateTransform(0, 18);
        Panel.SetZIndex(SnapshotLibraryPanel, 120);
    }

    private void AnimateToolInspector(Border panel, bool show)
    {
        // Use a per-panel generation so a stale closing animation cannot hide a newly
        // selected inspector when the user switches tools quickly.
        var generation = panel.Tag is int value ? value + 1 : 1;
        panel.Tag = generation;

        var transform = panel.RenderTransform as TranslateTransform;
        if (transform is null)
        {
            transform = new TranslateTransform(-18, 0);
            panel.RenderTransform = transform;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(200);

        panel.BeginAnimation(UIElement.OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.XProperty, null);

        if (show)
        {
            panel.Visibility = Visibility.Visible;
            panel.Opacity = 0;
            transform.X = -18;
            panel.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(-18, 0, duration) { EasingFunction = ease });
            return;
        }

        if (panel.Visibility != Visibility.Visible)
            return;

        var fade = new DoubleAnimation(panel.Opacity, 0, duration)
        {
            EasingFunction = ease
        };
        fade.Completed += (_, _) =>
        {
            if (panel.Tag is int current && current == generation)
            {
                panel.Visibility = Visibility.Collapsed;
                panel.BeginAnimation(UIElement.OpacityProperty, null);
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                panel.Opacity = 0;
                transform.X = -18;
            }
        };

        panel.BeginAnimation(UIElement.OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(transform.X, -18, duration) { EasingFunction = ease });
    }


    private void AnimateToolInspectorContent(EditorTool tool)
    {
        var contentName = tool switch
        {
            EditorTool.Highlight => "HighlightOptionsContent",
            EditorTool.Pen => "PenOptionsContent",
            EditorTool.Cover => "CoverOptionsContent",
            _ => null
        };

        if (contentName is null || FindName(contentName) is not FrameworkElement content)
            return;

        var transform = new TranslateTransform(0, 8);
        content.RenderTransform = transform;
        content.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(150);
        content.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, duration) { EasingFunction = ease });
    }

    private int _textExtractionPanelAnimationGeneration;
    private bool _isTextExtractionPanelClosing;

    private void SetTextExtractionPanelVisible(bool visible)
    {
        var panel = TextExtractionPanel;
        if (panel is null)
            return;

        TextExtractionButton.Style = visible
            ? (Style)FindResource("CapsuleActiveToolButtonStyle")
            : (Style)FindResource("SecondaryButtonStyle");

        // Ignore duplicate "show" requests while the drawer is already opening/open.
        if (visible && panel.Visibility == Visibility.Visible && !_isTextExtractionPanelClosing)
            return;

        var generation = ++_textExtractionPanelAnimationGeneration;
        var transform = panel.RenderTransform as TranslateTransform;
        if (transform is null)
        {
            transform = new TranslateTransform(34, 0);
            panel.RenderTransform = transform;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(220);

        panel.BeginAnimation(UIElement.OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.XProperty, null);

        if (visible)
        {
            _isTextExtractionPanelClosing = false;
            panel.Visibility = Visibility.Visible;
            panel.Opacity = 0;
            transform.X = 34;
            panel.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(34, 0, duration) { EasingFunction = ease });
            return;
        }

        if (panel.Visibility != Visibility.Visible)
            return;

        _isTextExtractionPanelClosing = true;
        var fade = new DoubleAnimation(panel.Opacity, 0, duration)
        {
            EasingFunction = ease
        };
        fade.Completed += (_, _) =>
        {
            if (_textExtractionPanelAnimationGeneration == generation)
            {
                _isTextExtractionPanelClosing = false;
                panel.Visibility = Visibility.Collapsed;
                panel.BeginAnimation(UIElement.OpacityProperty, null);
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                panel.Opacity = 0;
                transform.X = 34;
            }
        };

        panel.BeginAnimation(UIElement.OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(transform.X, 34, duration) { EasingFunction = ease });
    }


    private int _snapshotLibraryPanelAnimationGeneration;
    private bool _isSnapshotLibraryPanelClosing;

    private void SetSnapshotLibraryPanelVisible(bool visible)
    {
        var panel = SnapshotLibraryPanel;
        if (panel is null)
            return;

        SnapshotLibraryButton.Style = visible
            ? (Style)FindResource("CapsuleActiveToolButtonStyle")
            : (Style)FindResource("CapsuleToolButtonStyle");

        if (visible && panel.Visibility == Visibility.Visible && !_isSnapshotLibraryPanelClosing)
            return;

        var generation = ++_snapshotLibraryPanelAnimationGeneration;
        var transform = panel.RenderTransform as TranslateTransform;
        if (transform is null)
        {
            transform = new TranslateTransform(0, 18);
            panel.RenderTransform = transform;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(200);

        panel.BeginAnimation(UIElement.OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);

        if (visible)
        {
            _isSnapshotLibraryPanelClosing = false;
            panel.Visibility = Visibility.Visible;
            panel.Opacity = 0;
            transform.Y = 18;
            panel.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(18, 0, duration) { EasingFunction = ease });
            return;
        }

        if (panel.Visibility != Visibility.Visible)
            return;

        _isSnapshotLibraryPanelClosing = true;
        var fade = new DoubleAnimation(panel.Opacity, 0, duration)
        {
            EasingFunction = ease
        };
        fade.Completed += (_, _) =>
        {
            if (_snapshotLibraryPanelAnimationGeneration == generation)
            {
                _isSnapshotLibraryPanelClosing = false;
                panel.Visibility = Visibility.Collapsed;
                panel.BeginAnimation(UIElement.OpacityProperty, null);
                transform.BeginAnimation(TranslateTransform.YProperty, null);
                panel.Opacity = 0;
                transform.Y = 18;
            }
        };

        panel.BeginAnimation(UIElement.OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(transform.Y, 18, duration) { EasingFunction = ease });
    }


    private void CloseToolOptions_Click(object sender, RoutedEventArgs e)
    {
        SetTool(EditorTool.Select);
        e.Handled = true;
    }

    private void Organise_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _isBusy || _isDisposed)
            return;

        var organiser = new PdfPageOrganizerWindow(FilePath)
        {
            Owner = Window.GetWindow(this)
        };
        organiser.ShowDialog();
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
