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

    private readonly List<PdfMarkup> _markups = [];
    private PdfDocumentSession? _session;
    private EditorTool _activeTool = EditorTool.Select;
    private int _currentPage = 1;
    private bool _isBusy;
    private bool _isDirty;
    private bool _isDisposed;
    private bool _isDragging;
    private Point _dragStart;
    private Rectangle? _draftRectangle;
    private Polyline? _draftPolyline;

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
        SaveButton.IsEnabled = false;
        UndoButton.IsEnabled = false;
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
            MessageBox.Show(
                Window.GetWindow(this),
                $"PPS could not read this PDF.\n\n{ex.Message}",
                "PPS - PDF Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void PdfDocumentView_Unloaded(object sender, RoutedEventArgs e)
    {
        // A UserControl may be unloaded when its TabItem is deselected.
        // Do not dispose the PDF session here; it belongs to the document tab.
    }

    public void SetEditorMode()
    {
        SetTool(EditorTool.Highlight);
    }

    public void SaveChanges()
    {
        Save_Click(this, new RoutedEventArgs());
    }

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

    private async void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        await ChangeZoomAsync(-0.25);
    }

    private async void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        await ChangeZoomAsync(0.25);
    }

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
        _activeTool = tool;
        SelectToolButton.Background = tool == EditorTool.Select
            ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("SurfaceAltBrush");
        HighlightToolButton.Background = tool == EditorTool.Highlight
            ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("SurfaceAltBrush");
        PenToolButton.Background = tool == EditorTool.Pen
            ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("SurfaceAltBrush");
        CoverToolButton.Background = tool == EditorTool.Cover
            ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("SurfaceAltBrush");

        AnnotationCanvas.Cursor = tool == EditorTool.Select
            ? Cursors.Arrow
            : tool == EditorTool.Pen ? Cursors.Pen : Cursors.Cross;

        ReaderStatusText.Text = tool switch
        {
            EditorTool.Select => "Select tool · Ready",
            EditorTool.Highlight => "Highlight tool · Drag across an area to highlight",
            EditorTool.Pen => "Mark tool · Drag to draw on the page",
            EditorTool.Cover => "Cover patch · Drag a white patch over an area. Visual cover only; not secure redaction.",
            _ => "Ready"
        };
    }

    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_session == null || _isBusy || _activeTool == EditorTool.Select)
            return;

        _dragStart = e.GetPosition(AnnotationCanvas);
        _isDragging = true;
        AnnotationCanvas.CaptureMouse();

        if (_activeTool == EditorTool.Pen)
        {
            _draftPolyline = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromRgb(220, 25, 45)),
                StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round
            };
            _draftPolyline.Points.Add(_dragStart);
            AnnotationCanvas.Children.Add(_draftPolyline);
        }
        else
        {
            _draftRectangle = new Rectangle
            {
                Fill = _activeTool == EditorTool.Highlight
                    ? new SolidColorBrush(Color.FromArgb(105, 255, 225, 0))
                    : Brushes.White,
                Stroke = _activeTool == EditorTool.Cover
                    ? new SolidColorBrush(Color.FromRgb(210, 210, 210))
                    : Brushes.Transparent,
                StrokeThickness = _activeTool == EditorTool.Cover ? 0.8 : 0
            };

            Canvas.SetLeft(_draftRectangle, _dragStart.X);
            Canvas.SetTop(_draftRectangle, _dragStart.Y);
            AnnotationCanvas.Children.Add(_draftRectangle);
        }

        e.Handled = true;
    }

    private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || _session == null)
            return;

        var current = e.GetPosition(AnnotationCanvas);

        if (_activeTool == EditorTool.Pen && _draftPolyline != null)
        {
            _draftPolyline.Points.Add(current);
        }
        else if (_draftRectangle != null)
        {
            UpdateDraftRectangle(current);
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
                    points));
                MarkDocumentDirty();
            }
        }
        else if (_draftRectangle != null)
        {
            var left = Math.Min(_dragStart.X, end.X);
            var top = Math.Min(_dragStart.Y, end.Y);
            var width = Math.Abs(end.X - _dragStart.X);
            var height = Math.Abs(end.Y - _dragStart.Y);

            if (width >= 3 && height >= 3)
            {
                var kind = _activeTool == EditorTool.Highlight
                    ? PdfMarkupKind.Highlight
                    : PdfMarkupKind.Cover;

                _markups.Add(new PdfMarkup(
                    _currentPage,
                    kind,
                    left * pointScale,
                    top * pointScale,
                    width * pointScale,
                    height * pointScale,
                    Array.Empty<PdfMarkupPoint>()));

                MarkDocumentDirty();
            }
        }

        _draftRectangle = null;
        _draftPolyline = null;
        DrawMarkupsForCurrentPage();
    }

    private void UpdateDraftRectangle(Point current)
    {
        if (_draftRectangle == null)
            return;

        var left = Math.Min(_dragStart.X, current.X);
        var top = Math.Min(_dragStart.Y, current.Y);

        Canvas.SetLeft(_draftRectangle, left);
        Canvas.SetTop(_draftRectangle, top);
        _draftRectangle.Width = Math.Abs(current.X - _dragStart.X);
        _draftRectangle.Height = Math.Abs(current.Y - _dragStart.Y);
    }

    private void DrawMarkupsForCurrentPage()
    {
        if (_session == null)
            return;

        AnnotationCanvas.Children.Clear();
        var pixelScale = (96.0 * _session.Zoom) / 72.0;

        foreach (var markup in _markups.Where(item => item.PageNumber == _currentPage))
        {
            if (markup.Kind == PdfMarkupKind.Pen)
            {
                var polyline = new Polyline
                {
                    Stroke = new SolidColorBrush(Color.FromRgb(220, 25, 45)),
                    StrokeThickness = 3,
                    StrokeLineJoin = PenLineJoin.Round
                };

                foreach (var point in markup.Points)
                    polyline.Points.Add(new Point(point.X * pixelScale, point.Y * pixelScale));

                AnnotationCanvas.Children.Add(polyline);
                continue;
            }

            var rectangle = new Rectangle
            {
                Width = Math.Abs(markup.Width) * pixelScale,
                Height = Math.Abs(markup.Height) * pixelScale,
                Fill = markup.Kind == PdfMarkupKind.Highlight
                    ? new SolidColorBrush(Color.FromArgb(105, 255, 225, 0))
                    : Brushes.White,
                Stroke = markup.Kind == PdfMarkupKind.Cover
                    ? new SolidColorBrush(Color.FromRgb(210, 210, 210))
                    : Brushes.Transparent,
                StrokeThickness = markup.Kind == PdfMarkupKind.Cover ? 0.8 : 0
            };

            Canvas.SetLeft(rectangle, markup.X * pixelScale);
            Canvas.SetTop(rectangle, markup.Y * pixelScale);
            AnnotationCanvas.Children.Add(rectangle);
        }
    }

    private void MarkDocumentDirty()
    {
        if (_isDirty)
            return;

        _isDirty = true;
        SaveButton.Content = "Save *";
        ReaderStatusText.Text = "Unsaved PDF marks · Save to write them into this PDF";
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_markups.Count == 0 || _isBusy)
            return;

        _markups.RemoveAt(_markups.Count - 1);
        _isDirty = _markups.Count > 0;
        SaveButton.Content = _isDirty ? "Save *" : "Save";
        DrawMarkupsForCurrentPage();
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        ReaderStatusText.Text = _isDirty ? "Unsaved PDF marks" : "Last unsaved mark removed";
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
            "Save the marks into the current PDF file? This modifies the original PDF. Any existing digital signature may become invalid. Cover patches are visual overlays and do not securely remove the covered content.",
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
            SaveButton.Content = "Save";
            DirtyChanged?.Invoke(this, EventArgs.Empty);

            var page = await Task.Run(() => _session.RenderPage(_currentPage));
            DisplayPage(page);
            SetBusy(false, "Saved into the original PDF · Offline");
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
                    // Preserve the original save error for the user.
                }
            }

            ShowReaderError("Could not save changes into this PDF.", ex);
            SetBusy(false, "Save failed · Original file has been kept where possible");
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
                // Temporary-file cleanup is best effort.
            }
        }
    }

    private void DisplayPage(PdfRenderedPage page)
    {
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
        UndoButton.IsEnabled = _markups.Count > 0;
        SaveButton.IsEnabled = _isDirty;
        ZoomOutButton.IsEnabled = (_session?.Zoom ?? 1.0) > PdfDocumentSession.MinimumZoom;
        ZoomInButton.IsEnabled = (_session?.Zoom ?? 1.0) < PdfDocumentSession.MaximumZoom;

        if (!_isDirty)
            ReaderStatusText.Text = $"{page.PixelWidth:N0} × {page.PixelHeight:N0} px · Offline";
    }

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;
        PreviousPageButton.IsEnabled = !busy && _currentPage > 1;
        NextPageButton.IsEnabled = !busy && _currentPage < (_session?.PageCount ?? 0);
        ZoomOutButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) > PdfDocumentSession.MinimumZoom;
        ZoomInButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) < PdfDocumentSession.MaximumZoom;
        UndoButton.IsEnabled = !busy && _markups.Count > 0;
        SaveButton.IsEnabled = !busy && _isDirty;
        ReaderStatusText.Text = status;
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

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        _session?.Dispose();
        _session = null;
        GC.SuppressFinalize(this);
    }
}
