using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using PPS.PdfEngine;

namespace PPS.App;

public partial class PdfDocumentView : UserControl, IDisposable
{
    private enum EditorTool
    {
        Select,
        Highlight,
        Pen,
        Cover
    }

    private enum SampleTarget
    {
        None,
        CoverFill,
        CoverBorder
    }

    private readonly List<PdfMarkup> _markups = [];
    private PdfDocumentSession? _session;
    private PdfRenderedPage? _renderedPage;

    private EditorTool _activeTool = EditorTool.Select;
    private PdfMarkupShape _selectedCoverShape = PdfMarkupShape.Rectangle;
    private SampleTarget _sampleTarget = SampleTarget.None;

    private Color _highlightColor = Color.FromRgb(255, 255, 53);
    private Color _penColor = Color.FromRgb(220, 25, 45);
    private Color _coverFillColor = Colors.White;
    private Color _coverBorderColor = Colors.Black;

    private int _currentPage = 1;
    private bool _isBusy;
    private bool _isDirty;
    private bool _isDisposed;
    private bool _isDragging;

    private Point _dragStart;
    private Rectangle? _draftHighlight;
    private Shape? _draftCoverShape;
    private Polyline? _draftPolyline;
    private Polygon? _draftCoverPolygon;

    public string FilePath { get; }
    public bool IsDirty => _isDirty;

    public event EventHandler? DirtyChanged;
    public event Action<string>? BookmarkRequested;

    public PdfDocumentView(string filePath)
    {
        InitializeComponent();

        FilePath = Path.GetFullPath(filePath);
        DocumentNameText.Text = Path.GetFileName(FilePath);

        Loaded += PdfDocumentView_Loaded;
        Unloaded += PdfDocumentView_Unloaded;

        SetTool(EditorTool.Select);
        UpdateColourButtons();
        UpdateActionButtons();
        BorderWidthText.Text = "0 pt";
    }

    private async void PdfDocumentView_Loaded(object sender, RoutedEventArgs e)
    {
        if (_session != null || _isDisposed)
            return;

        SetBusy(true, "Opening PDF and rendering page 1...");

        try
        {
            _session = await Task.Run(() => new PdfDocumentSession(FilePath));
            _currentPage = 1;

            var page = await Task.Run(() => _session.RenderPage(_currentPage));
            DisplayPage(page);
            SetBusy(false, "PDF opened · Offline");
        }
        catch (Exception ex)
        {
            SetBusy(false, "Could not open this PDF.");
            ShowReaderError("PPS could not read this PDF.", ex);
        }
    }

    private void PdfDocumentView_Unloaded(object sender, RoutedEventArgs e)
    {
        // The document session belongs to its tab and survives tab selection changes.
    }

    public void SetEditorMode() => SetTool(EditorTool.Highlight);

    public void SaveChanges() => Save_Click(this, new RoutedEventArgs());

    private async void PreviousPage_Click(object sender, RoutedEventArgs e)
    {
        await NavigateToPageAsync(_currentPage - 1);
    }

    private async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        await NavigateToPageAsync(_currentPage + 1);
    }

    private async Task NavigateToPageAsync(int pageNumber)
    {
        var session = _session;
        if (session == null || _isBusy || pageNumber < 1 || pageNumber > session.PageCount)
            return;

        SetBusy(true, $"Rendering page {pageNumber}...");

        try
        {
            var page = await Task.Run(() => session.RenderPage(pageNumber));
            _currentPage = pageNumber;
            DisplayPage(page);
            PageScrollViewer.ScrollToTop();
            PageScrollViewer.ScrollToLeftEnd();
        }
        catch (Exception ex)
        {
            ShowReaderError("Could not render this page.", ex);
        }
        finally
        {
            SetBusy(false, "PDF opened · Offline");
        }
    }

    private async void ZoomOut_Click(object sender, RoutedEventArgs e) => await ChangeZoomAsync(-0.25);
    private async void ZoomIn_Click(object sender, RoutedEventArgs e) => await ChangeZoomAsync(0.25);

    private async Task ChangeZoomAsync(double change)
    {
        var session = _session;
        if (session == null || _isBusy)
            return;

        var targetZoom = Math.Clamp(
            session.Zoom + change,
            PdfDocumentSession.MinimumZoom,
            PdfDocumentSession.MaximumZoom);

        if (Math.Abs(targetZoom - session.Zoom) < 0.001)
            return;

        SetBusy(true, $"Rendering at {targetZoom:P0}...");

        try
        {
            var page = await Task.Run(() =>
            {
                session.SetZoom(targetZoom);
                return session.RenderPage(_currentPage);
            });

            DisplayPage(page);
        }
        catch (Exception ex)
        {
            ShowReaderError("Could not change PDF zoom.", ex);
        }
        finally
        {
            SetBusy(false, "PDF opened · Offline");
        }
    }

    private void SelectTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Select);
    private void HighlightTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Highlight);
    private void PenTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Pen);
    private void CoverTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Cover);

    private void SetTool(EditorTool tool)
    {
        _sampleTarget = SampleTarget.None;
        _activeTool = tool;

        var selectedBrush = (Brush)FindResource("AccentSoftBrush");
        var idleBrush = (Brush)FindResource("SurfaceAltBrush");

        SelectToolButton.Background = tool == EditorTool.Select ? selectedBrush : idleBrush;
        HighlightToolButton.Background = tool == EditorTool.Highlight ? selectedBrush : idleBrush;
        PenToolButton.Background = tool == EditorTool.Pen ? selectedBrush : idleBrush;
        CoverToolButton.Background = tool == EditorTool.Cover ? selectedBrush : idleBrush;

        AnnotationCanvas.Cursor = tool switch
        {
            EditorTool.Select => Cursors.Arrow,
            EditorTool.Pen => Cursors.Pen,
            _ => Cursors.Cross
        };

        ReaderStatusText.Text = tool switch
        {
            EditorTool.Select => "Select tool · Ready",
            EditorTool.Highlight => $"Highlight tool · {_highlightColor}",
            EditorTool.Pen => "Mark tool · Drag to draw freehand",
            EditorTool.Cover => "Cover tool · Choose a shape, fill colour and border, then drag on the page. Cover is visual only, not secure redaction.",
            _ => "Ready"
        };
    }

    private void HighlightQuickColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string hex)
            return;

        if (!TryParseColour(hex, out var color))
            return;

        _highlightColor = color;
        SetTool(EditorTool.Highlight);
        ReaderStatusText.Text = $"Highlight colour selected · {hex}";
    }

    private void HighlightMoreColors_Click(object sender, RoutedEventArgs e)
    {
        var selected = ChooseColor(_highlightColor);
        if (selected is null)
            return;

        _highlightColor = selected.Value;
        SetTool(EditorTool.Highlight);
        ReaderStatusText.Text = $"Custom highlight colour selected · {ToHex(_highlightColor)}";
    }

    private void CoverShape_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CoverShapeComboBox.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string shapeName ||
            !Enum.TryParse(shapeName, out PdfMarkupShape shape))
            return;

        _selectedCoverShape = shape;
        if (_activeTool == EditorTool.Cover)
            ReaderStatusText.Text = $"Cover shape · {shapeName}";
    }

    private void FillColor_Click(object sender, RoutedEventArgs e)
    {
        var selected = ChooseColor(_coverFillColor);
        if (selected is null)
            return;

        _coverFillColor = selected.Value;
        UpdateColourButtons();
        ReaderStatusText.Text = $"Cover fill colour · {ToHex(_coverFillColor)}";
    }

    private void BorderColor_Click(object sender, RoutedEventArgs e)
    {
        var selected = ChooseColor(_coverBorderColor);
        if (selected is null)
            return;

        _coverBorderColor = selected.Value;
        UpdateColourButtons();
        ReaderStatusText.Text = $"Cover border colour · {ToHex(_coverBorderColor)}";
    }

    private void SampleFillColor_Click(object sender, RoutedEventArgs e)
    {
        if (_renderedPage == null)
        {
            ReaderStatusText.Text = "Open a PDF page before sampling a colour.";
            return;
        }

        _sampleTarget = SampleTarget.CoverFill;
        AnnotationCanvas.Cursor = Cursors.Cross;
        ReaderStatusText.Text = "Colour picker active · Click the PDF page to sample a cover fill colour.";
    }

    private void SampleBorderColor_Click(object sender, RoutedEventArgs e)
    {
        if (_renderedPage == null)
        {
            ReaderStatusText.Text = "Open a PDF page before sampling a colour.";
            return;
        }

        _sampleTarget = SampleTarget.CoverBorder;
        AnnotationCanvas.Cursor = Cursors.Cross;
        ReaderStatusText.Text = "Colour picker active · Click the PDF page to sample a cover border colour.";
    }

    private void BorderWidth_Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BorderWidthText != null)
            BorderWidthText.Text = $"{BorderWidthSlider.Value:0} pt";
    }

    private Color? ChooseColor(Color initialColor)
    {
        var dialog = new ColorPaletteWindow(initialColor)
        {
            Owner = Window.GetWindow(this)
        };

        return dialog.ShowDialog() == true ? dialog.SelectedColor : null;
    }

    private void UpdateColourButtons()
    {
        if (FillColorButton == null || BorderColorButton == null)
            return;

        FillColorButton.Content = CreateColourButtonContent(_coverFillColor, "Fill");
        BorderColorButton.Content = CreateColourButtonContent(_coverBorderColor, "Border");
    }

    private static StackPanel CreateColourButtonContent(Color color, string label)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(new Border
        {
            Width = 15,
            Height = 13,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(color),
            BorderBrush = new SolidColorBrush(Color.FromRgb(150, 150, 155)),
            BorderThickness = new Thickness(0.7),
            Margin = new Thickness(0, 0, 5, 0)
        });
        panel.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }

    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_session == null || _isBusy)
            return;

        var point = e.GetPosition(AnnotationCanvas);

        if (_sampleTarget != SampleTarget.None)
        {
            SampleColourAt(point);
            e.Handled = true;
            return;
        }

        if (_activeTool == EditorTool.Select)
            return;

        _dragStart = point;
        _isDragging = true;
        AnnotationCanvas.CaptureMouse();

        if (_activeTool == EditorTool.Pen)
        {
            _draftPolyline = new Polyline
            {
                Stroke = new SolidColorBrush(_penColor),
                StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _draftPolyline.Points.Add(_dragStart);
            AnnotationCanvas.Children.Add(_draftPolyline);
        }
        else if (_selectedCoverShape == PdfMarkupShape.Freehand)
        {
            _draftCoverPolygon = CreateCoverPolygon();
            _draftCoverPolygon.Points.Add(_dragStart);
            AnnotationCanvas.Children.Add(_draftCoverPolygon);
        }
        else if (_activeTool == EditorTool.Highlight)
        {
            _draftHighlight = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(105, _highlightColor.R, _highlightColor.G, _highlightColor.B)),
                StrokeThickness = 0
            };
            Canvas.SetLeft(_draftHighlight, _dragStart.X);
            Canvas.SetTop(_draftHighlight, _dragStart.Y);
            AnnotationCanvas.Children.Add(_draftHighlight);
        }
        else
        {
            _draftCoverShape = CreateCoverShape(_selectedCoverShape, _coverFillColor, _coverBorderColor, BorderWidthSlider.Value);
            Canvas.SetLeft(_draftCoverShape, _dragStart.X);
            Canvas.SetTop(_draftCoverShape, _dragStart.Y);
            AnnotationCanvas.Children.Add(_draftCoverShape);
        }

        e.Handled = true;
    }

    private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_sampleTarget != SampleTarget.None)
        {
            AnnotationCanvas.Cursor = Cursors.Cross;
            return;
        }

        if (!_isDragging || _session == null)
            return;

        var current = e.GetPosition(AnnotationCanvas);

        if (_activeTool == EditorTool.Pen && _draftPolyline != null)
        {
            _draftPolyline.Points.Add(current);
        }
        else if (_activeTool == EditorTool.Cover && _selectedCoverShape == PdfMarkupShape.Freehand && _draftCoverPolygon != null)
        {
            _draftCoverPolygon.Points.Add(current);
        }
        else
        {
            UpdateDraftShape(current);
        }
    }

    private void AnnotationCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging || _session == null)
            return;

        var end = e.GetPosition(AnnotationCanvas);
        _isDragging = false;
        AnnotationCanvas.ReleaseMouseCapture();

        var pointScale = 72.0 / (96.0 * _session.Zoom);

        if (_activeTool == EditorTool.Pen && _draftPolyline != null)
        {
            var points = _draftPolyline.Points
                .Select(point => new PdfMarkupPoint(point.X * pointScale, point.Y * pointScale))
                .ToArray();

            if (points.Length > 1)
            {
                _markups.Add(new PdfMarkup(
                    _currentPage,
                    PdfMarkupKind.Pen,
                    0, 0, 0, 0,
                    points)
                {
                    BorderArgb = ToArgb(_penColor),
                    PenWidth = 2.4
                });
                MarkDocumentDirty();
            }
        }
        else if (_activeTool == EditorTool.Cover && _selectedCoverShape == PdfMarkupShape.Freehand && _draftCoverPolygon != null)
        {
            var points = _draftCoverPolygon.Points
                .Select(point => new PdfMarkupPoint(point.X * pointScale, point.Y * pointScale))
                .ToArray();

            if (points.Length >= 3)
            {
                _markups.Add(new PdfMarkup(
                    _currentPage,
                    PdfMarkupKind.CoverPen,
                    0, 0, 0, 0,
                    points)
                {
                    Shape = PdfMarkupShape.Freehand,
                    FillArgb = ToArgb(_coverFillColor),
                    BorderArgb = ToArgb(_coverBorderColor),
                    BorderWidth = BorderWidthSlider.Value
                });
                MarkDocumentDirty();
            }
        }
        else if (_activeTool == EditorTool.Highlight && _draftHighlight != null)
        {
            var bounds = GetDragBounds(_dragStart, end, false);
            if (bounds.Width >= 3 && bounds.Height >= 3)
            {
                _markups.Add(new PdfMarkup(
                    _currentPage,
                    PdfMarkupKind.Highlight,
                    bounds.Left * pointScale,
                    bounds.Top * pointScale,
                    bounds.Width * pointScale,
                    bounds.Height * pointScale,
                    Array.Empty<PdfMarkupPoint>())
                {
                    FillArgb = ToArgb(_highlightColor, 105)
                });
                MarkDocumentDirty();
            }
        }
        else if (_activeTool == EditorTool.Cover && _draftCoverShape != null)
        {
            var makeSquare = _selectedCoverShape is PdfMarkupShape.Square or PdfMarkupShape.Circle;
            var bounds = GetDragBounds(_dragStart, end, makeSquare);

            if (bounds.Width >= 3 && bounds.Height >= 3)
            {
                _markups.Add(new PdfMarkup(
                    _currentPage,
                    PdfMarkupKind.Cover,
                    bounds.Left * pointScale,
                    bounds.Top * pointScale,
                    bounds.Width * pointScale,
                    bounds.Height * pointScale,
                    Array.Empty<PdfMarkupPoint>())
                {
                    Shape = _selectedCoverShape,
                    FillArgb = ToArgb(_coverFillColor),
                    BorderArgb = ToArgb(_coverBorderColor),
                    BorderWidth = BorderWidthSlider.Value
                });
                MarkDocumentDirty();
            }
        }

        ClearDraftShapes();
        DrawMarkupsForCurrentPage();
        UpdateActionButtons();
    }

    private void UpdateDraftShape(Point current)
    {
        if (_draftHighlight != null)
        {
            var bounds = GetDragBounds(_dragStart, current, false);
            Canvas.SetLeft(_draftHighlight, bounds.Left);
            Canvas.SetTop(_draftHighlight, bounds.Top);
            _draftHighlight.Width = bounds.Width;
            _draftHighlight.Height = bounds.Height;
            return;
        }

        if (_draftCoverShape == null)
            return;

        var makeSquare = _selectedCoverShape is PdfMarkupShape.Square or PdfMarkupShape.Circle;
        var coverBounds = GetDragBounds(_dragStart, current, makeSquare);

        Canvas.SetLeft(_draftCoverShape, coverBounds.Left);
        Canvas.SetTop(_draftCoverShape, coverBounds.Top);
        _draftCoverShape.Width = coverBounds.Width;
        _draftCoverShape.Height = coverBounds.Height;

        if (_draftCoverShape is Polygon polygon && _selectedCoverShape == PdfMarkupShape.Trapezium)
            polygon.Points = CreateTrapeziumPoints(coverBounds.Width, coverBounds.Height);
    }

    private Polygon CreateCoverPolygon()
    {
        var polygon = new Polygon
        {
            Fill = new SolidColorBrush(_coverFillColor),
            Stroke = BorderWidthSlider.Value > 0
                ? new SolidColorBrush(_coverBorderColor)
                : Brushes.Transparent,
            StrokeThickness = BorderWidthToPixels(BorderWidthSlider.Value),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        return polygon;
    }

    private Shape CreateCoverShape(PdfMarkupShape shape, Color fill, Color border, double borderWidth)
    {
        Shape visual = shape switch
        {
            PdfMarkupShape.Circle => new Ellipse(),
            PdfMarkupShape.Trapezium => new Polygon(),
            PdfMarkupShape.RoundedRectangle => new Rectangle { RadiusX = 14, RadiusY = 14 },
            _ => new Rectangle()
        };

        visual.Fill = new SolidColorBrush(fill);
        visual.Stroke = borderWidth > 0
            ? new SolidColorBrush(border)
            : Brushes.Transparent;
        visual.StrokeThickness = BorderWidthToPixels(borderWidth);
        visual.StrokeLineJoin = PenLineJoin.Round;

        return visual;
    }

    private static PointCollection CreateTrapeziumPoints(double width, double height)
    {
        var inset = width * 0.20;
        return
        [
            new Point(inset, 0),
            new Point(width - inset, 0),
            new Point(width, height),
            new Point(0, height)
        ];
    }

    private double BorderWidthToPixels(double points) =>
        points * (96.0 * (_session?.Zoom ?? 1.0) / 72.0);

    private static (double Left, double Top, double Width, double Height) GetDragBounds(Point start, Point end, bool square)
    {
        var deltaX = end.X - start.X;
        var deltaY = end.Y - start.Y;
        var width = Math.Abs(deltaX);
        var height = Math.Abs(deltaY);

        if (square)
        {
            var size = Math.Max(width, height);
            width = size;
            height = size;
        }

        var left = deltaX < 0 ? start.X - (square ? width : 0) : start.X;
        var top = deltaY < 0 ? start.Y - (square ? height : 0) : start.Y;

        if (!square)
        {
            left = Math.Min(start.X, end.X);
            top = Math.Min(start.Y, end.Y);
        }

        return (left, top, width, height);
    }

    private void SampleColourAt(Point point)
    {
        var page = _renderedPage;
        if (page == null)
            return;

        var x = Math.Clamp((int)Math.Round(point.X), 0, page.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Round(point.Y), 0, page.PixelHeight - 1);
        var offset = checked(y * page.Stride + x * 4);

        if (offset < 0 || offset + 3 >= page.BgraPixels.Length)
            return;

        var b = page.BgraPixels[offset];
        var g = page.BgraPixels[offset + 1];
        var r = page.BgraPixels[offset + 2];
        var sampled = Color.FromRgb(r, g, b);

        if (_sampleTarget == SampleTarget.CoverFill)
        {
            _coverFillColor = sampled;
            ReaderStatusText.Text = $"Sampled cover fill colour · {ToHex(sampled)}";
        }
        else if (_sampleTarget == SampleTarget.CoverBorder)
        {
            _coverBorderColor = sampled;
            ReaderStatusText.Text = $"Sampled cover border colour · {ToHex(sampled)}";
        }

        _sampleTarget = SampleTarget.None;
        AnnotationCanvas.Cursor = _activeTool == EditorTool.Select ? Cursors.Arrow : Cursors.Cross;
        UpdateColourButtons();
    }

    private void DrawMarkupsForCurrentPage()
    {
        if (_session == null)
            return;

        AnnotationCanvas.Children.Clear();
        var pixelScale = (96.0 * _session.Zoom) / 72.0;

        foreach (var markup in _markups.Where(item => item.PageNumber == _currentPage))
        {
            var fillColor = FromArgb(markup.FillArgb);
            var borderColor = FromArgb(markup.BorderArgb);
            var borderThickness = BorderWidthToPixels(markup.BorderWidth);

            if (markup.Kind == PdfMarkupKind.Pen)
            {
                var line = new Polyline
                {
                    Stroke = new SolidColorBrush(borderColor),
                    StrokeThickness = Math.Max(1, markup.PenWidth * pixelScale),
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };

                foreach (var point in markup.Points)
                    line.Points.Add(new Point(point.X * pixelScale, point.Y * pixelScale));

                AnnotationCanvas.Children.Add(line);
                continue;
            }

            if (markup.Kind == PdfMarkupKind.CoverPen)
            {
                var polygon = new Polygon
                {
                    Fill = new SolidColorBrush(fillColor),
                    Stroke = markup.BorderWidth > 0 ? new SolidColorBrush(borderColor) : Brushes.Transparent,
                    StrokeThickness = borderThickness,
                    StrokeLineJoin = PenLineJoin.Round
                };

                foreach (var point in markup.Points)
                    polygon.Points.Add(new Point(point.X * pixelScale, point.Y * pixelScale));

                AnnotationCanvas.Children.Add(polygon);
                continue;
            }

            var visual = markup.Kind == PdfMarkupKind.Highlight
                ? (Shape)new Rectangle()
                : CreateCoverShape(markup.Shape, fillColor, borderColor, markup.BorderWidth);

            visual.Width = Math.Abs(markup.Width) * pixelScale;
            visual.Height = Math.Abs(markup.Height) * pixelScale;

            if (markup.Kind == PdfMarkupKind.Highlight)
            {
                visual.Fill = new SolidColorBrush(fillColor);
                visual.Stroke = Brushes.Transparent;
                visual.StrokeThickness = 0;
            }

            if (visual is Polygon trapezium && markup.Shape == PdfMarkupShape.Trapezium)
                trapezium.Points = CreateTrapeziumPoints(visual.Width, visual.Height);

            Canvas.SetLeft(visual, markup.X * pixelScale);
            Canvas.SetTop(visual, markup.Y * pixelScale);
            AnnotationCanvas.Children.Add(visual);
        }
    }

    private void ClearDraftShapes()
    {
        _draftHighlight = null;
        _draftCoverShape = null;
        _draftPolyline = null;
        _draftCoverPolygon = null;
    }

    private void MarkDocumentDirty()
    {
        _isDirty = _markups.Count > 0;
        UpdateActionButtons();

        if (_isDirty)
            ReaderStatusText.Text = "Unsaved PDF marks · Undo or Save to write the changes into this PDF";

        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_markups.Count == 0 || _isBusy)
            return;

        _markups.RemoveAt(_markups.Count - 1);
        _isDirty = _markups.Count > 0;

        DrawMarkupsForCurrentPage();
        UpdateActionButtons();
        DirtyChanged?.Invoke(this, EventArgs.Empty);

        ReaderStatusText.Text = _isDirty
            ? "Last mark undone · Other unsaved marks remain"
            : "All unsaved marks undone";
    }

    private void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        BookmarkRequested?.Invoke(FilePath);
        ReaderStatusText.Text = "Added to PPS bookmarks";
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _isBusy || !_isDirty || _markups.Count == 0)
            return;

        var answer = MessageBox.Show(
            Window.GetWindow(this),
            "Save the marks into the current PDF file? This modifies the original PDF. Existing digital signatures may become invalid. Cover shapes are visual overlays and do not securely remove the covered content.",
            "Save PDF changes",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
            return;

        SetBusy(true, "Saving marks into the PDF...");

        var temporaryPath = Path.Combine(
            Path.GetDirectoryName(FilePath)!,
            $".{Path.GetFileNameWithoutExtension(FilePath)}.{Guid.NewGuid():N}.pps-tmp.pdf");

        var snapshot = _markups.ToArray();

        try
        {
            await Task.Run(() => PdfMarkupWriter.SaveWithMarkups(FilePath, temporaryPath, snapshot));

            _session.Dispose();
            _session = null;

            File.Move(temporaryPath, FilePath, true);

            _session = await Task.Run(() => new PdfDocumentSession(FilePath));
            _markups.Clear();
            _isDirty = false;

            var page = await Task.Run(() => _session.RenderPage(_currentPage));
            DisplayPage(page);

            SetBusy(false, "Saved into the original PDF · Offline");
            DirtyChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            if (_session == null && File.Exists(FilePath))
            {
                try
                {
                    _session = await Task.Run(() => new PdfDocumentSession(FilePath));
                }
                catch
                {
                    // Keep the original save exception for the diagnostic message.
                }
            }

            ShowReaderError("Could not save changes into this PDF. The original PDF has been retained where possible.", ex);
            SetBusy(false, "Save failed · Original file retained where possible");
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Best-effort cleanup of the temporary PDF.
            }

            UpdateActionButtons();
        }
    }

    private void DisplayPage(PdfRenderedPage page)
    {
        _renderedPage = page;

        var bitmap = BitmapSource.Create(
            page.PixelWidth,
            page.PixelHeight,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            page.BgraPixels,
            page.Stride);

        bitmap.Freeze();

        PageLayer.Width = page.PixelWidth;
        PageLayer.Height = page.PixelHeight;
        PageImage.Width = page.PixelWidth;
        PageImage.Height = page.PixelHeight;
        AnnotationCanvas.Width = page.PixelWidth;
        AnnotationCanvas.Height = page.PixelHeight;
        PageImage.Source = bitmap;

        DrawMarkupsForCurrentPage();

        PageIndicatorText.Text = $"Page {page.PageNumber} of {_session?.PageCount ?? 0}";
        ZoomText.Text = $"{(_session?.Zoom ?? 1.0):P0}";
        PreviousPageButton.IsEnabled = page.PageNumber > 1;
        NextPageButton.IsEnabled = page.PageNumber < (_session?.PageCount ?? 0);
        ZoomOutButton.IsEnabled = (_session?.Zoom ?? 1.0) > PdfDocumentSession.MinimumZoom;
        ZoomInButton.IsEnabled = (_session?.Zoom ?? 1.0) < PdfDocumentSession.MaximumZoom;

        if (!_isDirty)
            ReaderStatusText.Text = $"{page.PixelWidth:N0} × {page.PixelHeight:N0} px · Offline";

        UpdateActionButtons();
    }

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;

        PreviousPageButton.IsEnabled = !busy && _currentPage > 1;
        NextPageButton.IsEnabled = !busy && _currentPage < (_session?.PageCount ?? 0);
        ZoomOutButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) > PdfDocumentSession.MinimumZoom;
        ZoomInButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) < PdfDocumentSession.MaximumZoom;

        UpdateActionButtons();
        ReaderStatusText.Text = status;
    }

    private void UpdateActionButtons()
    {
        if (SaveButton == null || UndoButton == null)
            return;

        UndoButton.IsEnabled = !_isBusy && _markups.Count > 0;
        SaveButton.IsEnabled = !_isBusy && _isDirty && _markups.Count > 0;
        SaveButton.Content = _isDirty ? "Save *" : "Save";
    }

    private void ShowReaderError(string heading, Exception exception)
    {
        MessageBox.Show(
            Window.GetWindow(this),
            $"{heading}\n\n{exception.Message}",
            "PPS - PDF Reader",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static uint ToArgb(Color color, byte? alpha = null)
    {
        var a = alpha ?? color.A;
        return ((uint)a << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
    }

    private static Color FromArgb(uint value) =>
        Color.FromArgb(
            (byte)(value >> 24),
            (byte)(value >> 16),
            (byte)(value >> 8),
            (byte)value);

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static bool TryParseColour(string value, out Color color)
    {
        try
        {
            color = (Color)ColorConverter.ConvertFromString(value);
            return true;
        }
        catch
        {
            color = Colors.Transparent;
            return false;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        _session?.Dispose();
        _session = null;
        _renderedPage = null;
        GC.SuppressFinalize(this);
    }
}
