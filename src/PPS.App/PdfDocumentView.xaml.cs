using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;
using PPS.PdfEngine;
using PPS.App.Services;
using PPS.App.Themes;
using System.Printing;
using System.Windows.Xps;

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

    private enum SelectionDragMode
    {
        None,
        Move,
        Resize
    }

    private enum ResizeHandle
    {
        None,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left
    }

    private readonly record struct MarkupBounds(double Left, double Top, double Right, double Bottom)
    {
        public double Width => Math.Max(0, Right - Left);
        public double Height => Math.Max(0, Bottom - Top);
    }

    private readonly List<PdfMarkup> _markups = [];
    private readonly PdfMarkupHistory _markupHistory = new();
    private readonly Dictionary<int, IReadOnlyList<PdfTextCharacter>> _pageTextCharacters = [];
    private readonly PdfTextExtractionService _textExtractionService = new();
    private CancellationTokenSource? _textExtractionCancellation;
    private bool _isTextSelecting;
    private Canvas? _textSelectionCanvas;
    private Point _textSelectionStart;
    private int _textSelectionPageNumber;
    private string _selectedPdfText = string.Empty;
    private int _textExtractionRunId;

    private CancellationTokenSource? _searchCancellation;
    private readonly List<PdfTextSearchMatch> _searchMatches = [];
    private int _activeSearchMatchIndex = -1;
    private int _searchRunId;
    private bool _suppressSearchTextChanged;

    private bool _isAreaSelecting;
    private Canvas? _areaSelectionCanvas;
    private Rectangle? _areaSelectionRectangle;
    private Point _areaSelectionStart;
    private int _areaSelectionPageNumber;
    private bool _restoreExtractionPanelAfterArea;

    private readonly Dictionary<int, IReadOnlyList<PdfPageLink>> _pageLinks = [];
    private readonly List<PdfFormField> _formFields = [];
    private readonly Dictionary<string, string> _formValues = new(StringComparer.Ordinal);
    private bool _hasFormEdits;

    private PdfDocumentSession? _session;
    private PdfRenderedPage? _renderedPage;
    private HwndSource? _dpiHookSource;
    private double _activeRenderDpi = 96.0;
    private int _dpiRefreshGeneration;
    private const int WmDpiChanged = 0x02E0;

    private EditorTool _activeTool = EditorTool.Select;
    private SampleTarget _sampleTarget = SampleTarget.None;
    private SelectionDragMode _selectionDragMode = SelectionDragMode.None;
    private ResizeHandle _activeResizeHandle = ResizeHandle.None;

    private PdfMarkupShape _selectedCoverShape = PdfMarkupShape.Rectangle;
    private Color _highlightColor = Color.FromRgb(255, 255, 53);
    private Color _penColor = Color.FromRgb(220, 25, 45);
    private Color _coverFillColor = Colors.White;
    private Color _coverBorderColor = Colors.Black;

    private int _currentPage = 1;
    private int _selectedMarkupIndex = -1;

    private bool _isBusy;
    private bool _isDirty;
    private bool _isDisposed;
    private bool _isDrawing;
    private bool _selectionChangedDuringDrag;
    private bool _isSpacePanActive;
    private bool _isPanning;

    private Point _drawStart;
    private Point _selectionDragStart;
    private Point _panStartPoint;
    private double _panStartHorizontalOffset;
    private double _panStartVerticalOffset;

    private Rectangle? _draftHighlight;
    private Shape? _draftCoverShape;
    private Polyline? _draftPenLine;
    private Polygon? _draftCoverPolygon;

    private PdfMarkup? _selectionOriginalMarkup;
    private List<PdfMarkup>? _selectionSnapshot;

    // Continuous reader state: virtualized page controls plus a bounded bitmap cache.
    private const int MaximumCachedPageBitmaps = 7;
    private readonly ObservableCollection<PdfPageItem> _pageItems = [];
    private readonly List<double> _pageTopOffsets = [];
    private readonly Dictionary<int, PdfPageViewport> _realizedPageViewports = [];
    private readonly Dictionary<int, PdfRenderedPage> _pageBitmapCache = [];
    private readonly Dictionary<int, LinkedListNode<int>> _pageCacheNodes = [];
    private readonly LinkedList<int> _pageCacheLru = [];
    private readonly Dictionary<int, Task<PdfRenderedPage?>> _pageRenderTasks = [];
    private readonly Canvas _emptyAnnotationCanvas = new();
    private readonly Canvas _emptySelectionCanvas = new();
    private PdfPageViewport? _activePageViewport;
    private int _renderGeneration;
    private int _scrollAnimationVersion;

    private Canvas AnnotationCanvas => _activePageViewport?.MarkupCanvas ?? _emptyAnnotationCanvas;
    private Canvas SelectionCanvas => _activePageViewport?.SelectionLayer ?? _emptySelectionCanvas;

    public string FilePath { get; private set; }
    public bool IsDirty => _isDirty;
    public int PageCount => _session?.PageCount ?? 0;
    public string FileSizeDisplay
    {
        get
        {
            try
            {
                var bytes = new FileInfo(FilePath).Length;
                if (bytes < 1024) return $"{bytes} B";
                if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KB";
                return $"{bytes / (1024d * 1024d):0.#} MB";
            }
            catch
            {
                return "Unknown size";
            }
        }
    }

    private string? _cachedPdfPassword;

    public event EventHandler? DirtyChanged;
    public event EventHandler? FilePathChanged;
    public event EventHandler? DocumentReady;
    public event EventHandler? DocumentSaved;

    public PdfDocumentView(string filePath)
    {
        InitializeComponent();

        FilePath = Path.GetFullPath(filePath);
        PdfPagesItemsControl.ItemsSource = _pageItems;
        Loaded += PdfDocumentView_Loaded;

        InitializeFloatingToolOptions();
        InitializePageBookmarks();
        SetTool(EditorTool.Select);
        UpdateColourButtons();
        UpdateActionButtons();
        BorderWidthText.Text = "0 pt";
        PenWidthText.Text = $"{PenWidthSlider.Value:0.0} pt";
    }


    private string? RequestPdfPassword(bool passwordWasRejected)
    {
        return Dispatcher.Invoke(() =>
        {
            if (passwordWasRejected)
                _cachedPdfPassword = null;

            if (!passwordWasRejected && _cachedPdfPassword is not null)
                return _cachedPdfPassword;

            var dialog = new PdfPasswordDialog(passwordWasRejected)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() != true)
                return null;

            _cachedPdfPassword = dialog.Password;
            return dialog.Password;
        });
    }

    private PdfDocumentSession CreateDocumentSession(
        string path,
        IReadOnlyList<int>? pageRotations = null,
        double? renderDpi = null)
    {
        ValidatePdfFileBeforeOpen(path);
        var session = new PdfDocumentSession(
            path,
            RequestPdfPassword,
            renderDpi ?? _activeRenderDpi);

        if (pageRotations is not null && pageRotations.Count == session.PageCount)
            session.SetPageRotationsSnapshot(pageRotations);

        return session;
    }

    private static void ValidatePdfFileBeforeOpen(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("The selected PDF file could not be found.", path);

        var fileInfo = new FileInfo(path);
        if (fileInfo.Length == 0)
            throw new InvalidDataException("The selected file is empty (0 bytes). It is not a readable PDF.");

        var headerBytes = new byte[(int)Math.Min(fileInfo.Length, 1024)];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytesRead = stream.Read(headerBytes, 0, headerBytes.Length);
        var header = Encoding.ASCII.GetString(headerBytes, 0, bytesRead);
        if (!header.Contains("%PDF-", StringComparison.Ordinal))
            throw new InvalidDataException("The selected file does not contain a PDF header. Choose a valid .pdf document.");
    }

    private string GetPdfOpenFailureHeading(Exception exception)
    {
        if (!File.Exists(FilePath))
            return "The PDF file could not be found. It may have been moved or deleted.";

        try
        {
            var fileInfo = new FileInfo(FilePath);
            if (fileInfo.Length == 0)
                return "This file is empty and cannot be opened as a PDF.";

            var header = new byte[(int)Math.Min(fileInfo.Length, 1024)];
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var count = stream.Read(header, 0, header.Length);
            if (!Encoding.ASCII.GetString(header, 0, count).Contains("%PDF-", StringComparison.Ordinal))
                return "This file is not a valid PDF. Please choose a PDF document.";
        }
        catch (UnauthorizedAccessException)
        {
            return "PPS cannot access this file. Check the file permissions and try again.";
        }
        catch (IOException)
        {
            return "PPS could not read this file. It may be in use or unavailable.";
        }

        return exception is InvalidDataException
            ? "This PDF appears to be corrupted, incomplete or unsupported."
            : "PPS could not read this PDF. Check that the file is intact and try again.";
    }

    private void DisposeSessionAfterOpenFailure()
    {
        var failedSession = _session;
        _session = null;
        failedSession?.Dispose();

        ClearPageBitmapCache();
        _pageItems.Clear();
        _pageTopOffsets.Clear();
        _pageLinks.Clear();
        _formFields.Clear();
        _formValues.Clear();
        _pageTextCharacters.Clear();
        _renderedPage = null;
    }

    private double GetEffectiveRenderDpi()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return Math.Clamp(
            96.0 * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY),
            96.0,
            384.0);
    }

    private void AttachDpiChangeListener()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source ||
            ReferenceEquals(_dpiHookSource, source))
        {
            return;
        }

        DetachDpiChangeListener();
        _dpiHookSource = source;
        source.AddHook(WindowDpiChangedHook);
    }

    private void DetachDpiChangeListener()
    {
        if (_dpiHookSource == null)
            return;

        _dpiHookSource.RemoveHook(WindowDpiChangedHook);
        _dpiHookSource = null;
    }

    private IntPtr WindowDpiChangedHook(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == WmDpiChanged && !_isDisposed)
        {
            Dispatcher.BeginInvoke(
                new Action(() => _ = RefreshRenderDpiAsync()),
                DispatcherPriority.ContextIdle);
        }

        return IntPtr.Zero;
    }

    private async Task RefreshRenderDpiAsync()
    {
        var session = _session;
        if (session == null || _isDisposed)
            return;

        var targetDpi = GetEffectiveRenderDpi();
        if (Math.Abs(targetDpi - _activeRenderDpi) < 0.5)
            return;

        var generation = Interlocked.Increment(ref _dpiRefreshGeneration);
        try
        {
            await Task.Run(() => session.SetRenderDpi(targetDpi));

            if (_isDisposed ||
                generation != Volatile.Read(ref _dpiRefreshGeneration) ||
                !ReferenceEquals(session, _session))
            {
                return;
            }

            _activeRenderDpi = targetDpi;
            ClearPageBitmapCache();
            RequestVisiblePageRenders();
            ReaderStatusText.Text = $"Display changed · PDF pages refreshed at {targetDpi:0} DPI";
        }
        catch (Exception ex)
        {
            if (!_isDisposed && generation == Volatile.Read(ref _dpiRefreshGeneration))
                ReaderStatusText.Text = $"Could not refresh PDF display resolution: {ex.Message}";
        }
    }

    public void ShowPrintPreview() => Print_Click(this, new RoutedEventArgs());

    public void FocusSearch()
    {
        if (_session == null || _isDisposed)
            return;

        TextExtractionPanel.Visibility = Visibility.Collapsed;
        SearchPanel.Visibility = Visibility.Visible;
        SearchTextBox.Focus();
        SearchTextBox.SelectAll();
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => FocusSearch();

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressSearchTextChanged)
            _ = RunDocumentSearchAsync(SearchTextBox.Text);
    }

    private async Task RunDocumentSearchAsync(string query)
    {
        _searchCancellation?.Cancel();
        _searchCancellation = null;
        var runId = Interlocked.Increment(ref _searchRunId);

        if (string.IsNullOrWhiteSpace(query) || _session == null)
        {
            _searchMatches.Clear();
            _activeSearchMatchIndex = -1;
            SearchMatchCountText.Text = "0 of 0";
            RefreshSearchHighlights();
            return;
        }

        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        SearchMatchCountText.Text = "Searching…";

        try
        {
            // Avoid scanning the full document on every keystroke.
            await Task.Delay(140, cancellation.Token);
            var session = _session;
            if (session == null)
                return;

            var matches = await Task.Run(
                () => session.SearchText(query, cancellation.Token),
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            if (runId != Volatile.Read(ref _searchRunId) ||
                !ReferenceEquals(session, _session))
                return;

            _searchMatches.Clear();
            _searchMatches.AddRange(matches);
            _activeSearchMatchIndex = _searchMatches.Count > 0 ? 0 : -1;
            UpdateSearchMatchCounter();
            RefreshSearchHighlights();

            if (_activeSearchMatchIndex >= 0)
                await NavigateToSearchMatchAsync(_activeSearchMatchIndex);
        }
        catch (OperationCanceledException)
        {
            // A newer query or a closed search panel replaced this request.
        }
        catch (Exception ex)
        {
            if (runId == Volatile.Read(ref _searchRunId))
            {
                SearchMatchCountText.Text = "Search error";
                ReaderStatusText.Text = $"Could not search this PDF: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;

            cancellation.Dispose();
        }
    }

    private void UpdateSearchMatchCounter()
    {
        SearchMatchCountText.Text = _searchMatches.Count == 0 ||
                                    _activeSearchMatchIndex < 0
            ? "0 of 0"
            : $"{_activeSearchMatchIndex + 1} of {_searchMatches.Count}";
    }

    private async Task NavigateToSearchMatchAsync(int matchIndex)
    {
        if (_session == null || matchIndex < 0 || matchIndex >= _searchMatches.Count)
            return;

        _activeSearchMatchIndex = matchIndex;
        UpdateSearchMatchCounter();

        var match = _searchMatches[matchIndex];
        await NavigateToPageAsync(match.PageNumber, smooth: false);

        var region = match.Regions.FirstOrDefault();
        if (region != null)
        {
            var pixelScale = (96.0 * _session.Zoom) / 72.0;
            var targetOffset = GetPageTopOffset(match.PageNumber) + 8 +
                               region.Y * pixelScale -
                               Math.Max(40, PageScrollViewer.ViewportHeight * 0.32);

            await AnimateScrollToOffsetAsync(Math.Max(0, targetOffset));
            await Dispatcher.InvokeAsync(
                () => UpdateCurrentPageFromViewport(),
                DispatcherPriority.Render);
        }

        RefreshSearchHighlights();
    }

    private async void SearchNext_Click(object sender, RoutedEventArgs e) =>
        await MoveSearchMatchAsync(1);

    private async void SearchPrevious_Click(object sender, RoutedEventArgs e) =>
        await MoveSearchMatchAsync(-1);

    private async Task MoveSearchMatchAsync(int direction)
    {
        if (_searchMatches.Count == 0)
            return;

        var next = (_activeSearchMatchIndex + direction) % _searchMatches.Count;
        if (next < 0)
            next += _searchMatches.Count;

        await NavigateToSearchMatchAsync(next);
    }

    private async void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await MoveSearchMatchAsync(
                (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseSearchPanel();
        }
    }

    private void CloseSearch_Click(object sender, RoutedEventArgs e) => CloseSearchPanel();

    private void CloseSearchPanel()
    {
        _searchCancellation?.Cancel();
        Interlocked.Increment(ref _searchRunId);
        SearchPanel.Visibility = Visibility.Collapsed;

        _suppressSearchTextChanged = true;
        SearchTextBox.Clear();
        _suppressSearchTextChanged = false;

        _searchMatches.Clear();
        _activeSearchMatchIndex = -1;
        SearchMatchCountText.Text = "0 of 0";
        RefreshSearchHighlights();
    }

    private void RefreshSearchHighlights()
    {
        foreach (var viewport in _realizedPageViewports.Values.ToArray())
            DrawSearchHighlightsForPage(viewport.PageNumber, viewport.SearchHighlightLayer);
    }

    private void DrawSearchHighlightsForPage(int pageNumber, Canvas targetCanvas)
    {
        targetCanvas.Children.Clear();
        if (_session == null || _searchMatches.Count == 0)
            return;

        var pixelScale = (96.0 * _session.Zoom) / 72.0;

        for (var matchIndex = 0; matchIndex < _searchMatches.Count; matchIndex++)
        {
            var match = _searchMatches[matchIndex];
            if (match.PageNumber != pageNumber)
                continue;

            var isActive = matchIndex == _activeSearchMatchIndex;
            var fill = isActive
                ? new SolidColorBrush(Color.FromArgb(112, 242, 92, 67))
                : new SolidColorBrush(Color.FromArgb(68, 242, 92, 67));
            var border = new SolidColorBrush(isActive
                ? Color.FromRgb(209, 37, 52)
                : Color.FromArgb(150, 242, 92, 67));
            fill.Freeze();
            border.Freeze();

            foreach (var region in match.Regions)
            {
                var highlight = new Rectangle
                {
                    Width = Math.Max(2, region.Width * pixelScale),
                    Height = Math.Max(2, region.Height * pixelScale),
                    Fill = fill,
                    Stroke = border,
                    StrokeThickness = isActive ? 1.4 : 0.65,
                    IsHitTestVisible = false
                };

                Canvas.SetLeft(highlight, region.X * pixelScale);
                Canvas.SetTop(highlight, region.Y * pixelScale);
                targetCanvas.Children.Add(highlight);
            }
        }
    }

    internal void HandlePageLinkActivated(PdfPageLink link)
    {
        if (link.DestinationPage is int destinationPage &&
            destinationPage >= 1 && destinationPage <= PageCount)
        {
            _ = NavigateToPageAsync(destinationPage);
            return;
        }

        if (string.IsNullOrWhiteSpace(link.ExternalUri) ||
            !Uri.TryCreate(link.ExternalUri, UriKind.Absolute, out var uri) ||
            !(uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
              uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            ReaderStatusText.Text = "PPS blocked an unsupported PDF link destination.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not open this link: {ex.Message}";
        }
    }

    private void BeginAreaSelection()
    {
        if (_session == null || _isBusy || _isAreaSelecting)
            return;

        _restoreExtractionPanelAfterArea =
            TextExtractionPanel.Visibility == Visibility.Visible;
        TextExtractionPanel.Visibility = Visibility.Collapsed;
        SearchPanel.Visibility = Visibility.Collapsed;

        _isAreaSelecting = true;
        _areaSelectionRectangle = null;
        _areaSelectionCanvas = null;
        _areaSelectionPageNumber = _currentPage;

        foreach (var viewport in _realizedPageViewports.Values)
        {
            viewport.SelectionLayer.Visibility = Visibility.Visible;
            viewport.SelectionLayer.Cursor = Cursors.Cross;
            viewport.SelectionLayer.Children.Clear();
        }

        ReaderStatusText.Text = "Select Area · Drag over the PDF page to extract text · Esc cancels";
    }

    private void CancelAreaSelection()
    {
        if (!_isAreaSelecting)
            return;

        _isAreaSelecting = false;
        _areaSelectionCanvas?.ReleaseMouseCapture();
        _areaSelectionCanvas = null;
        _areaSelectionRectangle = null;

        foreach (var viewport in _realizedPageViewports.Values)
        {
            viewport.SelectionLayer.Children.Clear();
            viewport.SelectionLayer.Visibility = _activeTool == EditorTool.Select
                ? Visibility.Visible
                : Visibility.Collapsed;
            viewport.SelectionLayer.Cursor = Cursors.Arrow;
        }

        if (_restoreExtractionPanelAfterArea)
            TextExtractionPanel.Visibility = Visibility.Visible;

        _restoreExtractionPanelAfterArea = false;
        ReaderStatusText.Text = "Area selection cancelled.";
    }

    private async Task ExtractSelectedAreaAsync(int pageNumber, Rect selectedRegion)
    {
        var session = _session;
        if (session == null || _isBusy || selectedRegion.Width < 4 || selectedRegion.Height < 4)
            return;

        var sourceZoom = session.Zoom;
        const double ocrZoom = 300.0 / 96.0;
        var runId = Interlocked.Increment(ref _textExtractionRunId);

        _textExtractionCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _textExtractionCancellation = cancellation;

        TextExtractionPanel.Visibility = Visibility.Visible;
        TextExtractionTextBox.Clear();
        TextExtractionProgressBar.Value = 0;
        TextExtractionProgressBar.IsIndeterminate = true;
        TextExtractionProgressBar.Visibility = Visibility.Visible;
        TextExtractionStatusText.Text = "Rendering selected region at 300 DPI…";
        CancelExtractionButton.Visibility = Visibility.Visible;
        CancelExtractionButton.IsEnabled = true;
        RunExtractionButtonState(false);

        try
        {
            var rendered = await Task.Run(
                () => session.RenderPageAtZoom(pageNumber, ocrZoom, applyRotation: false),
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();

            var scale = ocrZoom / sourceZoom;
            var left = Math.Clamp(
                (int)Math.Floor(selectedRegion.Left * scale),
                0,
                rendered.PixelWidth - 1);
            var top = Math.Clamp(
                (int)Math.Floor(selectedRegion.Top * scale),
                0,
                rendered.PixelHeight - 1);
            var right = Math.Clamp(
                (int)Math.Ceiling(selectedRegion.Right * scale),
                left + 1,
                rendered.PixelWidth);
            var bottom = Math.Clamp(
                (int)Math.Ceiling(selectedRegion.Bottom * scale),
                top + 1,
                rendered.PixelHeight);

            var cropWidth = right - left;
            var cropHeight = bottom - top;
            var cropStride = checked(cropWidth * 4);
            var croppedPixels = new byte[checked(cropStride * cropHeight)];

            for (var row = 0; row < cropHeight; row++)
            {
                var sourceOffset = checked((top + row) * rendered.Stride + left * 4);
                var targetOffset = checked(row * cropStride);
                Buffer.BlockCopy(
                    rendered.BgraPixels,
                    sourceOffset,
                    croppedPixels,
                    targetOffset,
                    cropStride);
            }

            TextExtractionStatusText.Text =
                $"Running Windows OCR · selected region {cropWidth:N0} × {cropHeight:N0} px · 300 DPI";

            var result = await _textExtractionService.ExtractImageAreaAsync(
                croppedPixels,
                cropWidth,
                cropHeight,
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            if (runId != Volatile.Read(ref _textExtractionRunId))
                return;

            TextExtractionTextBox.Text = result.Text;
            TextExtractionProgressBar.IsIndeterminate = false;
            TextExtractionProgressBar.Value = 100;
            TextExtractionStatusText.Text = string.IsNullOrWhiteSpace(result.Text)
                ? "Area OCR complete · No readable text found · Offline"
                : $"Area OCR complete · {result.Text.Length:N0} characters · 300 DPI · Offline";
        }
        catch (OperationCanceledException)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = "Area extraction cancelled.";
        }
        catch (Exception ex)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = ex.Message;
        }
        finally
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
            {
                TextExtractionProgressBar.IsIndeterminate = false;
                TextExtractionProgressBar.Visibility = Visibility.Collapsed;
                CancelExtractionButton.Visibility = Visibility.Collapsed;
                RunExtractionButtonState(true);
            }

            if (ReferenceEquals(_textExtractionCancellation, cancellation))
                _textExtractionCancellation = null;

            cancellation.Dispose();
        }
    }

    private async void PdfDocumentView_Loaded(object sender, RoutedEventArgs e)
    {
        AttachDpiChangeListener();

        if (_session != null || _isDisposed)
            return;

        _activeRenderDpi = GetEffectiveRenderDpi();
        SetBusy(true, "Opening PDF and preparing continuous pages...");

        try
        {
            _session = await Task.Run(() =>
            {
                var session = CreateDocumentSession(FilePath, renderDpi: _activeRenderDpi);
                session.SetZoom(ThemeManager.DefaultZoomPercent / 100.0);
                return session;
            });

            var session = _session ?? throw new InvalidOperationException("PDF session was not created.");

            try
            {
                var navigation = await Task.Run(() => session.GetNavigationMetadata());
                SetDocumentOutline(navigation.Outlines);
                _pageLinks.Clear();
                foreach (var pair in navigation.LinksByPage)
                    _pageLinks[pair.Key] = pair.Value;
            }
            catch
            {
                // Outline/link metadata is optional. A malformed outline must not prevent reading the pages.
                SetDocumentOutline(Array.Empty<PdfOutlineEntry>());
                _pageLinks.Clear();
            }

            try
            {
                var formFields = await Task.Run(() => session.GetFormFields());
                _formFields.Clear();
                _formFields.AddRange(formFields);
                _formValues.Clear();
                foreach (var fieldGroup in formFields.GroupBy(field => field.Name, StringComparer.Ordinal))
                    _formValues[fieldGroup.Key] = fieldGroup.First().Value;
                _hasFormEdits = false;
            }
            catch (Exception formError)
            {
                _formFields.Clear();
                _formValues.Clear();
                ReaderStatusText.Text = $"PDF opened · Interactive form fields unavailable: {formError.Message}";
            }

            var dimensions = await Task.Run(() => ReadPageDimensions(session));
            SetPageGeometry(dimensions);

            _currentPage = Math.Clamp(
                ThemeManager.GetLastPage(FilePath),
                1,
                session.PageCount);

            await Dispatcher.InvokeAsync(() =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            }, DispatcherPriority.Loaded);

            await NavigateToPageAsync(_currentPage, smooth: false);
            var firstPage = await EnsurePageRenderedAsync(_currentPage);
            if (firstPage == null)
                throw new InvalidDataException("The first visible page could not be rendered.");

            InitialLoadingOverlay.Visibility = Visibility.Collapsed;
            UpdateCurrentPageToolbar();
            SetBusy(false, "PDF opened · Continuous scroll · Offline");
            DocumentReady?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            DisposeSessionAfterOpenFailure();
            InitialLoadingOverlay.Visibility = Visibility.Collapsed;
            SetBusy(false, "Opening cancelled · PDF was not opened");
        }
        catch (Exception ex)
        {
            DisposeSessionAfterOpenFailure();
            InitialLoadingOverlay.Visibility = Visibility.Collapsed;
            SetBusy(false, "Could not open this PDF.");
            ShowReaderError(GetPdfOpenFailureHeading(ex), ex);
        }
    }

    public void SetEditorMode() => SetTool(EditorTool.Highlight);
    public void SaveChanges() => Save_Click(this, new RoutedEventArgs());

    private void OnFormFieldChanged(PdfFormField field, string value)
    {
        if (field.IsReadOnly || _isBusy || _isDisposed)
            return;

        _formValues[field.Name] = value;
        _hasFormEdits = true;
        _isDirty = true;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        UpdateActionButtons();
        ReaderStatusText.Text = $"Form field updated · {field.Name} · Unsaved changes";

        foreach (var viewport in _realizedPageViewports.Values)
        {
            if (viewport.PageNumber != field.PageNumber)
                viewport.RefreshFormValues(_formValues);
        }
    }

    private async void PreviousPage_Click(object sender, RoutedEventArgs e) =>
        await NavigateToPageAsync(_currentPage - 1);

    private async void NextPage_Click(object sender, RoutedEventArgs e) =>
        await NavigateToPageAsync(_currentPage + 1);

    private async Task NavigateToPageAsync(int pageNumber, bool smooth = true)
    {
        var session = _session;
        if (session == null || (_isBusy && smooth) ||
            pageNumber < 1 || pageNumber > session.PageCount)
            return;

        var targetOffset = Math.Max(0, GetPageTopOffset(pageNumber));
        if (smooth)
            await AnimateScrollToOffsetAsync(targetOffset);
        else
            PageScrollViewer.ScrollToVerticalOffset(targetOffset);

        await Dispatcher.InvokeAsync(() => UpdateCurrentPageFromViewport(), DispatcherPriority.Render);
        await EnsurePageRenderedAsync(pageNumber);
    }

    private async Task AnimateScrollToOffsetAsync(double targetOffset)
    {
        var version = ++_scrollAnimationVersion;
        var startOffset = PageScrollViewer.VerticalOffset;
        var distance = targetOffset - startOffset;

        if (Math.Abs(distance) < 1.0)
        {
            PageScrollViewer.ScrollToVerticalOffset(targetOffset);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        const double durationMilliseconds = 240;

        while (stopwatch.Elapsed.TotalMilliseconds < durationMilliseconds &&
               version == _scrollAnimationVersion &&
               !_isDisposed)
        {
            var progress = Math.Clamp(stopwatch.Elapsed.TotalMilliseconds / durationMilliseconds, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            PageScrollViewer.ScrollToVerticalOffset(startOffset + distance * eased);
            await Task.Delay(16);
        }

        if (version == _scrollAnimationVersion && !_isDisposed)
            PageScrollViewer.ScrollToVerticalOffset(targetOffset);
    }

    private async void ZoomOut_Click(object sender, RoutedEventArgs e) =>
        await ChangeZoomAsync(-0.10);

    private async void ZoomIn_Click(object sender, RoutedEventArgs e) =>
        await ChangeZoomAsync(0.10);

    private async void PdfDocumentView_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || !PageScrollViewer.IsMouseOver)
            return;

        // Cancel any in-flight page scroll before changing the zoom scale.
        _scrollAnimationVersion++;
        e.Handled = true;
        var anchor = e.GetPosition(PageScrollViewer);
        await ChangeZoomAsync(e.Delta > 0 ? 0.10 : -0.10, anchor);
    }

    private async Task ChangeZoomAsync(double change, Point? viewportAnchor = null)
    {
        var session = _session;
        if (session == null || _isBusy || _isDisposed)
            return;

        var targetZoom = Math.Clamp(
            Math.Round((session.Zoom + change) * 10.0, MidpointRounding.AwayFromZero) / 10.0,
            PdfDocumentSession.MinimumZoom,
            PdfDocumentSession.MaximumZoom);

        await SetZoomAsync(targetZoom, viewportAnchor);
    }

    private async Task SetZoomAsync(double requestedZoom, Point? viewportAnchor = null)
    {
        var session = _session;
        if (session == null || _isBusy || _isDisposed)
            return;

        var targetZoom = Math.Clamp(
            requestedZoom,
            PdfDocumentSession.MinimumZoom,
            PdfDocumentSession.MaximumZoom);

        if (Math.Abs(targetZoom - session.Zoom) < 0.001)
            return;

        var anchor = viewportAnchor ?? new Point(
            Math.Max(0, PageScrollViewer.ViewportWidth / 2),
            Math.Max(0, PageScrollViewer.ViewportHeight / 2));
        var anchorPage = Math.Clamp(_currentPage, 1, session.PageCount);
        var oldItem = _pageItems.ElementAtOrDefault(anchorPage - 1);
        var oldPageHeight = Math.Max(1, oldItem?.PixelHeight ?? 1);
        var oldPageWidth = Math.Max(1, oldItem?.PixelWidth ?? 1);
        var oldFrameOrigin = _activePageViewport?.Frame.TranslatePoint(
            new Point(0, 0), PageScrollViewer) ?? new Point(0, 0);

        var normalizedY = Math.Clamp((anchor.Y - oldFrameOrigin.Y) / oldPageHeight, 0, 1);
        var normalizedX = Math.Clamp((anchor.X - oldFrameOrigin.X) / oldPageWidth, 0, 1);

        SetBusy(true, $"Rendering continuous pages at {targetZoom:P0}...");

        try
        {
            await Task.Run(() => session.SetZoom(targetZoom));
            var dimensions = await Task.Run(() => ReadPageDimensions(session));

            ClearPageBitmapCache();
            _pageTextCharacters.Clear();
            _selectedPdfText = string.Empty;
            SetPageGeometry(dimensions);

            await Dispatcher.InvokeAsync(() =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            }, DispatcherPriority.Loaded);

            var newItem = _pageItems.ElementAtOrDefault(anchorPage - 1);
            var newPageHeight = Math.Max(1, newItem?.PixelHeight ?? oldPageHeight);
            var newPageWidth = Math.Max(1, newItem?.PixelWidth ?? oldPageWidth);
            var newPageTop = GetPageTopOffset(anchorPage) + 8;
            var restoredVerticalOffset = newPageTop + normalizedY * newPageHeight - anchor.Y;

            var newFrameOriginX = _realizedPageViewports.TryGetValue(anchorPage, out var anchorViewport)
                ? anchorViewport.Frame.TranslatePoint(new Point(0, 0), PageScrollViewer).X
                : oldFrameOrigin.X;
            var restoredHorizontalOffset = PageScrollViewer.HorizontalOffset +
                newFrameOriginX + normalizedX * newPageWidth - anchor.X;

            PageScrollViewer.ScrollToVerticalOffset(Math.Max(0, restoredVerticalOffset));
            PageScrollViewer.ScrollToHorizontalOffset(Math.Max(0, restoredHorizontalOffset));

            await Dispatcher.InvokeAsync(() => UpdateCurrentPageFromViewport(), DispatcherPriority.Render);
            RequestVisiblePageRenders();
        }
        catch (Exception ex)
        {
            ShowReaderError("Could not change PDF zoom.", ex);
        }
        finally
        {
            SetBusy(false, "PDF opened · Continuous scroll · Offline");
        }
    }

    private async void FitWidth_Click(object sender, RoutedEventArgs e) =>
        await FitToViewportAsync(fitPage: false);

    private async void FitPage_Click(object sender, RoutedEventArgs e) =>
        await FitToViewportAsync(fitPage: true);

    private async void ResetZoom_Click(object sender, RoutedEventArgs e) =>
        await SetZoomAsync(1.0);

    private async Task FitToViewportAsync(bool fitPage)
    {
        var session = _session;
        if (session == null || _isBusy || PageScrollViewer.ViewportWidth <= 0 ||
            PageScrollViewer.ViewportHeight <= 0)
            return;

        var page = Math.Clamp(_currentPage, 1, session.PageCount);
        var dimensions = await Task.Run(() => session.GetPageDimensions(page));
        var availableWidth = Math.Max(1, PageScrollViewer.ViewportWidth - 36);
        var widthScale = availableWidth / Math.Max(1, dimensions.Width);

        var fitScale = widthScale;
        if (fitPage)
        {
            var availableHeight = Math.Max(1, PageScrollViewer.ViewportHeight - 36);
            var heightScale = availableHeight / Math.Max(1, dimensions.Height);
            fitScale = Math.Min(widthScale, heightScale);
        }

        // Dimensions are measured at the current render zoom, so convert the
        // viewport ratio back into a PDF zoom value.
        await SetZoomAsync(session.Zoom * fitScale);
    }

    private async Task RotateCurrentPageAsync(int degrees)
    {
        var session = _session;
        if (session == null || _isBusy || _isDisposed)
            return;

        var pageNumber = _currentPage;
        try
        {
            session.RotatePage(pageNumber, degrees);
            _renderGeneration++;
            ClearPageBitmapCache();

            var dimensions = await Task.Run(() => ReadPageDimensions(session));
            SetPageGeometry(dimensions);

            await Dispatcher.InvokeAsync(() =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            }, DispatcherPriority.Loaded);

            await NavigateToPageAsync(pageNumber, smooth: false);
            await EnsurePageRenderedAsync(pageNumber);

            ReaderStatusText.Text = $"Page {pageNumber} rotated {(degrees > 0 ? "clockwise" : "counter-clockwise")} · Unsaved PDF contents unchanged";
        }
        catch (Exception ex)
        {
            ShowReaderError("Could not rotate this PDF page.", ex);
        }
    }

    private async void RotateClockwise_Click(object sender, RoutedEventArgs e) =>
        await RotateCurrentPageAsync(90);

    private async void RotateCounterClockwise_Click(object sender, RoutedEventArgs e) =>
        await RotateCurrentPageAsync(-90);

    private void PdfDocumentView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isAreaSelecting)
        {
            CancelAreaSelection();
            e.Handled = true;
            return;
        }

        var textInputFocused = IsTextInputFocused();
        if (!textInputFocused && (e.Key == Key.Delete || e.Key == Key.Back))
        {
            DeleteSelectedMarkup();
            e.Handled = true;
            return;
        }

        var controlPressed = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shiftPressed = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (controlPressed && !textInputFocused)
        {
            if (e.Key == Key.P)
            {
                ShowPrintPreview();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F)
            {
                FocusSearch();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Z && shiftPressed)
            {
                Redo_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Z)
            {
                Undo_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Y)
            {
                Redo_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.C && !string.IsNullOrWhiteSpace(_selectedPdfText))
            {
                try
                {
                    Clipboard.SetText(_selectedPdfText);
                    ReaderStatusText.Text = $"Copied {_selectedPdfText.Length:N0} selected PDF text characters.";
                }
                catch (Exception ex)
                {
                    ReaderStatusText.Text = $"Could not copy selected text: {ex.Message}";
                }

                e.Handled = true;
                return;
            }
        }

        if (!controlPressed && !textInputFocused)
        {
            switch (e.Key)
            {
                case Key.Home:
                    _ = NavigateToPageAsync(1);
                    e.Handled = true;
                    return;
                case Key.End:
                    _ = NavigateToPageAsync(PageCount);
                    e.Handled = true;
                    return;
                case Key.PageUp:
                    _ = NavigateToPageAsync(_currentPage - 1);
                    e.Handled = true;
                    return;
                case Key.PageDown:
                    _ = NavigateToPageAsync(_currentPage + 1);
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key != Key.Space || textInputFocused)
            return;

        if (!_isSpacePanActive)
        {
            _isSpacePanActive = true;
            Mouse.OverrideCursor = Cursors.Hand;
        }

        // Do not let Space activate a focused button or scroll the document.
        e.Handled = true;
    }

    private void PdfDocumentView_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || !_isSpacePanActive)
            return;

        EndSpacePan();
        e.Handled = true;
    }

    private bool IsTextInputFocused()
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

    private void PageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _scrollAnimationVersion++;
    }

    private void PageScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isSpacePanActive)
        {
            Keyboard.Focus(this);
            return;
        }

        if (_isBusy)
            return;

        _isPanning = true;
        _panStartPoint = e.GetPosition(PageScrollViewer);
        _panStartHorizontalOffset = PageScrollViewer.HorizontalOffset;
        _panStartVerticalOffset = PageScrollViewer.VerticalOffset;

        PageScrollViewer.CaptureMouse();
        Mouse.OverrideCursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void PageScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isPanning)
        {
            var current = e.GetPosition(PageScrollViewer);
            var delta = current - _panStartPoint;

            PageScrollViewer.ScrollToHorizontalOffset(_panStartHorizontalOffset - delta.X);
            PageScrollViewer.ScrollToVerticalOffset(_panStartVerticalOffset - delta.Y);
            Mouse.OverrideCursor = Cursors.SizeAll;
            e.Handled = true;
        }
        else if (_isSpacePanActive)
        {
            Mouse.OverrideCursor = Cursors.Hand;
        }
    }

    private void PageScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning)
            return;

        _isPanning = false;
        PageScrollViewer.ReleaseMouseCapture();
        Mouse.OverrideCursor = _isSpacePanActive ? Cursors.Hand : null;
        e.Handled = true;
    }

    private void EndSpacePan()
    {
        _isSpacePanActive = false;
        _isPanning = false;

        if (PageScrollViewer.IsMouseCaptured)
            PageScrollViewer.ReleaseMouseCapture();

        Mouse.OverrideCursor = null;
    }

    private void PdfDocumentView_Unloaded(object sender, RoutedEventArgs e)
    {
        EndSpacePan();
        Interlocked.Increment(ref _textExtractionRunId);
        _textExtractionCancellation?.Cancel();
        _textSelectionCanvas?.ReleaseMouseCapture();
        _textSelectionCanvas = null;
        _isTextSelecting = false;
        _scrollAnimationVersion++;
        _renderGeneration++;
    }

    private void SelectTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Select);
    private void HighlightTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Highlight);
    private void PenTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Pen);
    private void CoverTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Cover);

    private void SetTool(EditorTool tool)
    {
        _sampleTarget = SampleTarget.None;
        if (tool != EditorTool.Select && _isTextSelecting)
        {
            _isTextSelecting = false;
            _textSelectionCanvas?.ReleaseMouseCapture();
            _textSelectionCanvas = null;
        }
        _activeTool = tool;

        var activeStyle = (Style)FindResource("ActiveIconButtonStyle");
        var idleStyle = (Style)FindResource("IconButtonStyle");

        SelectToolButton.Style = tool == EditorTool.Select ? activeStyle : idleStyle;
        HighlightToolButton.Style = tool == EditorTool.Highlight ? activeStyle : idleStyle;
        PenToolButton.Style = tool == EditorTool.Pen ? activeStyle : idleStyle;
        CoverToolButton.Style = tool == EditorTool.Cover ? activeStyle : idleStyle;

        HighlightOptionsPanel.Visibility = tool == EditorTool.Highlight
            ? Visibility.Visible : Visibility.Collapsed;
        CoverOptionsPanel.Visibility = tool == EditorTool.Cover
            ? Visibility.Visible : Visibility.Collapsed;
        PenOptionsPanel.Visibility = tool == EditorTool.Pen
            ? Visibility.Visible : Visibility.Collapsed;

        foreach (var viewport in _realizedPageViewports.Values)
        {
            viewport.SelectionLayer.Visibility = tool == EditorTool.Select
                ? Visibility.Visible : Visibility.Collapsed;
            viewport.MarkupCanvas.Cursor = tool switch
            {
                EditorTool.Select => Cursors.Arrow,
                EditorTool.Pen => Cursors.Pen,
                _ => Cursors.Cross
            };
        }

        SelectionCanvas.Visibility = tool == EditorTool.Select
            ? Visibility.Visible : Visibility.Collapsed;
        AnnotationCanvas.Cursor = tool switch
        {
            EditorTool.Select => Cursors.Arrow,
            EditorTool.Pen => Cursors.Pen,
            _ => Cursors.Cross
        };

        ReaderStatusText.Text = tool switch
        {
            EditorTool.Select => "Selection tool · Select a mark to move or reshape it using the handles",
            EditorTool.Highlight => $"Highlight layer · {ToHex(_highlightColor)} · Draw, then select to reshape",
            EditorTool.Pen => $"Pen tool · {ToHex(_penColor)} · Draw freehand marks",
            EditorTool.Cover => "Cover layer · Choose a shape, fill and border, then draw. Visual cover only; not secure redaction.",
            _ => "Ready"
        };

        DrawSelectionHandles();
    }

    // ---------------------------------------------------------------------
    // Contextual highlight controls
    // ---------------------------------------------------------------------

    private void HighlightQuickColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string hex ||
            !TryParseColour(hex, out var color))
            return;

        _highlightColor = color;
        HighlightColourValueText.Text = ToHex(_highlightColor);
        SetTool(EditorTool.Highlight);
        ReaderStatusText.Text = $"Highlight colour · {ToHex(_highlightColor)}";
    }

    private void HighlightMoreColors_Click(object sender, RoutedEventArgs e)
    {
        var selected = ChooseColor(_highlightColor);
        if (selected is null)
            return;

        _highlightColor = selected.Value;
        HighlightColourValueText.Text = ToHex(_highlightColor);
        SetTool(EditorTool.Highlight);
        ReaderStatusText.Text = $"Custom highlight colour · {ToHex(_highlightColor)}";
    }

    // ---------------------------------------------------------------------
    // Contextual cover controls
    // ---------------------------------------------------------------------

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
        ReaderStatusText.Text = $"Cover fill · {ToHex(_coverFillColor)}";
    }

    private void BorderColor_Click(object sender, RoutedEventArgs e)
    {
        var selected = ChooseColor(_coverBorderColor);
        if (selected is null)
            return;

        _coverBorderColor = selected.Value;
        UpdateColourButtons();
        ReaderStatusText.Text = $"Cover border · {ToHex(_coverBorderColor)}";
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
        ReaderStatusText.Text = "Colour picker · Click any point on the visible PDF page to sample the cover fill.";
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
        ReaderStatusText.Text = "Colour picker · Click any point on the visible PDF page to sample the cover border.";
    }

    private void BorderWidth_Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BorderWidthText != null)
            BorderWidthText.Text = $"{BorderWidthSlider.Value:0} pt";
    }

    // ---------------------------------------------------------------------
    // Contextual pen controls
    // ---------------------------------------------------------------------

    private void PenColor_Click(object sender, RoutedEventArgs e)
    {
        var selected = ChooseColor(_penColor);
        if (selected is null)
            return;

        _penColor = selected.Value;
        PenColorButton.Content = CreateColourButtonContent(_penColor, "Pen");
        ReaderStatusText.Text = $"Pen colour · {ToHex(_penColor)}";
    }

    private void PenWidth_Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PenWidthText != null && PenWidthSlider != null)
            PenWidthText.Text = $"{PenWidthSlider.Value:0.0} pt";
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
        PenColorButton.Content = CreateColourButtonContent(_penColor, "Pen");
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

    // ---------------------------------------------------------------------
    // Drawing tools
    // ---------------------------------------------------------------------

    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_session == null || _isBusy || _activeTool == EditorTool.Select)
            return;

        var point = e.GetPosition(AnnotationCanvas);

        if (_sampleTarget != SampleTarget.None)
        {
            SampleColourAt(point);
            e.Handled = true;
            return;
        }

        _drawStart = point;
        _isDrawing = true;
        AnnotationCanvas.CaptureMouse();

        if (_activeTool == EditorTool.Pen)
        {
            _draftPenLine = new Polyline
            {
                Stroke = new SolidColorBrush(_penColor),
                StrokeThickness = BorderWidthToPixels(PenWidthSlider.Value),
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _draftPenLine.Points.Add(_drawStart);
            AnnotationCanvas.Children.Add(_draftPenLine);
        }
        else if (_activeTool == EditorTool.Highlight)
        {
            _draftHighlight = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(
                    105, _highlightColor.R, _highlightColor.G, _highlightColor.B)),
                StrokeThickness = 0
            };

            Canvas.SetLeft(_draftHighlight, _drawStart.X);
            Canvas.SetTop(_draftHighlight, _drawStart.Y);
            AnnotationCanvas.Children.Add(_draftHighlight);
        }
        else if (_selectedCoverShape == PdfMarkupShape.Freehand)
        {
            _draftCoverPolygon = CreateCoverPolygon();
            _draftCoverPolygon.Points.Add(_drawStart);
            AnnotationCanvas.Children.Add(_draftCoverPolygon);
        }
        else
        {
            _draftCoverShape = CreateCoverShape(
                _selectedCoverShape,
                _coverFillColor,
                _coverBorderColor,
                BorderWidthSlider.Value);

            Canvas.SetLeft(_draftCoverShape, _drawStart.X);
            Canvas.SetTop(_draftCoverShape, _drawStart.Y);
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

        if (!_isDrawing || _session == null)
            return;

        var current = e.GetPosition(AnnotationCanvas);

        if (_activeTool == EditorTool.Pen && _draftPenLine != null)
        {
            AddPointIfMoved(_draftPenLine.Points, current, 1.5);
        }
        else if (_activeTool == EditorTool.Highlight && _draftHighlight != null)
        {
            UpdateDraftRectangle(current);
        }
        else if (_activeTool == EditorTool.Cover &&
                 _selectedCoverShape == PdfMarkupShape.Freehand &&
                 _draftCoverPolygon != null)
        {
            AddPointIfMoved(_draftCoverPolygon.Points, current, 2.0);

            // Close automatically when the stroke returns to its starting point.
            if (_draftCoverPolygon.Points.Count >= 5 &&
                Distance(current, _drawStart) <= 14)
            {
                CommitFreehandCover();
            }
        }
        else if (_draftCoverShape != null)
        {
            UpdateDraftCoverShape(current);
        }
    }

    private void AnnotationCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawing || _session == null)
            return;

        var end = e.GetPosition(AnnotationCanvas);
        _isDrawing = false;
        AnnotationCanvas.ReleaseMouseCapture();

        var pointScale = 72.0 / (96.0 * _session.Zoom);

        if (_activeTool == EditorTool.Pen && _draftPenLine != null)
        {
            var points = _draftPenLine.Points
                .Select(point => new PdfMarkupPoint(point.X * pointScale, point.Y * pointScale))
                .ToArray();

            if (points.Length >= 2)
            {
                AddMarkup(new PdfMarkup(
                    _currentPage, PdfMarkupKind.Pen,
                    0, 0, 0, 0, points)
                {
                    BorderArgb = ToArgb(_penColor),
                    PenWidth = PenWidthSlider.Value
                });
            }
        }
        else if (_activeTool == EditorTool.Highlight && _draftHighlight != null)
        {
            var bounds = GetDragBounds(_drawStart, end, false);

            if (bounds.Width >= 3 && bounds.Height >= 3)
            {
                AddMarkup(new PdfMarkup(
                    _currentPage, PdfMarkupKind.Highlight,
                    bounds.Left * pointScale,
                    bounds.Top * pointScale,
                    bounds.Width * pointScale,
                    bounds.Height * pointScale,
                    Array.Empty<PdfMarkupPoint>())
                {
                    FillArgb = ToArgb(_highlightColor, 105)
                });
            }
        }
        else if (_activeTool == EditorTool.Cover &&
                 _selectedCoverShape == PdfMarkupShape.Freehand &&
                 _draftCoverPolygon != null)
        {
            // A Polygon is closed automatically from the final point back to the first.
            CommitFreehandCover();
            e.Handled = true;
            return;
        }
        else if (_activeTool == EditorTool.Cover && _draftCoverShape != null)
        {
            var preserveSquare = IsSquareShape(_selectedCoverShape);
            var bounds = GetDragBounds(_drawStart, end, preserveSquare);

            if (bounds.Width >= 3 && bounds.Height >= 3)
            {
                AddMarkup(new PdfMarkup(
                    _currentPage, PdfMarkupKind.Cover,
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
            }
        }

        ClearDraftShapes();
        DrawMarkupsForCurrentPage();
        UpdateActionButtons();
    }

    private void CommitFreehandCover()
    {
        if (_draftCoverPolygon == null || _session == null)
            return;

        var visualPoints = _draftCoverPolygon.Points.ToList();
        if (visualPoints.Count > 1 && Distance(visualPoints[0], visualPoints[^1]) <= 14)
            visualPoints.RemoveAt(visualPoints.Count - 1);

        if (visualPoints.Count < 3)
        {
            _isDrawing = false;
            AnnotationCanvas.ReleaseMouseCapture();
            ClearDraftShapes();
            DrawMarkupsForCurrentPage();
            return;
        }

        var pointScale = 72.0 / (96.0 * _session.Zoom);
        var pdfPoints = visualPoints
            .Select(point => new PdfMarkupPoint(point.X * pointScale, point.Y * pointScale))
            .ToArray();

        var left = pdfPoints.Min(point => point.X);
        var top = pdfPoints.Min(point => point.Y);
        var right = pdfPoints.Max(point => point.X);
        var bottom = pdfPoints.Max(point => point.Y);

        _isDrawing = false;
        AnnotationCanvas.ReleaseMouseCapture();

        AddMarkup(new PdfMarkup(
            _currentPage, PdfMarkupKind.CoverPen,
            left, top, right - left, bottom - top, pdfPoints)
        {
            Shape = PdfMarkupShape.Freehand,
            FillArgb = ToArgb(_coverFillColor),
            BorderArgb = ToArgb(_coverBorderColor),
            BorderWidth = BorderWidthSlider.Value
        });

        ClearDraftShapes();
        DrawMarkupsForCurrentPage();
        ReaderStatusText.Text = "Closed freehand cover layer · Select it to reshape";
    }

    private static void AddPointIfMoved(PointCollection points, Point current, double minimumDistance)
    {
        if (points.Count == 0 || Distance(points[^1], current) >= minimumDistance)
            points.Add(current);
    }

    private static double Distance(Point first, Point second)
    {
        var dx = second.X - first.X;
        var dy = second.Y - first.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private void UpdateDraftRectangle(Point current)
    {
        if (_draftHighlight == null)
            return;

        var bounds = GetDragBounds(_drawStart, current, false);
        Canvas.SetLeft(_draftHighlight, bounds.Left);
        Canvas.SetTop(_draftHighlight, bounds.Top);
        _draftHighlight.Width = bounds.Width;
        _draftHighlight.Height = bounds.Height;
    }

    private void UpdateDraftCoverShape(Point current)
    {
        if (_draftCoverShape == null)
            return;

        var bounds = GetDragBounds(_drawStart, current, IsSquareShape(_selectedCoverShape));

        Canvas.SetLeft(_draftCoverShape, bounds.Left);
        Canvas.SetTop(_draftCoverShape, bounds.Top);
        _draftCoverShape.Width = bounds.Width;
        _draftCoverShape.Height = bounds.Height;

        if (_draftCoverShape is Polygon polygon &&
            _selectedCoverShape == PdfMarkupShape.Trapezium)
        {
            polygon.Points = CreateTrapeziumPoints(bounds.Width, bounds.Height);
        }
    }

    private Polygon CreateCoverPolygon()
    {
        return new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(
                215, _coverFillColor.R, _coverFillColor.G, _coverFillColor.B)),
            Stroke = BorderWidthSlider.Value > 0
                ? new SolidColorBrush(_coverBorderColor)
                : Brushes.Transparent,
            StrokeThickness = BorderWidthToPixels(BorderWidthSlider.Value),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
    }

    private Shape CreateCoverShape(
        PdfMarkupShape shape,
        Color fill,
        Color border,
        double borderWidth)
    {
        Shape visual = shape switch
        {
            PdfMarkupShape.Circle => new Ellipse(),
            PdfMarkupShape.Trapezium => new Polygon(),
            PdfMarkupShape.RoundedRectangle or PdfMarkupShape.RoundedSquare =>
                new Rectangle { RadiusX = 14, RadiusY = 14 },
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

    private static bool IsSquareShape(PdfMarkupShape shape) =>
        shape is PdfMarkupShape.Square or
                 PdfMarkupShape.RoundedSquare or
                 PdfMarkupShape.Circle;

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

    private static (double Left, double Top, double Width, double Height) GetDragBounds(
        Point start,
        Point end,
        bool square)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var width = Math.Abs(dx);
        var height = Math.Abs(dy);

        if (square)
        {
            var size = Math.Max(width, height);
            width = size;
            height = size;
        }

        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);

        return (left, top, width, height);
    }

    // ---------------------------------------------------------------------
    // Selection layer: move, resize and reshape any existing mark
    // ---------------------------------------------------------------------

    private async void SelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isAreaSelecting && _session != null && !_isBusy && sender is Canvas areaCanvas)
        {
            _areaSelectionCanvas = areaCanvas;
            _areaSelectionPageNumber = _activePageViewport?.PageNumber ?? _currentPage;
            _areaSelectionStart = e.GetPosition(areaCanvas);
            _areaSelectionRectangle = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(45, 242, 92, 67)),
                Stroke = new SolidColorBrush(Color.FromRgb(242, 92, 67)),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 2 },
                IsHitTestVisible = false
            };
            areaCanvas.Children.Clear();
            areaCanvas.Children.Add(_areaSelectionRectangle);
            areaCanvas.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (_activeTool != EditorTool.Select || _session == null || _isBusy)
            return;

        var sourceCanvas = sender as Canvas ?? SelectionCanvas;
        var point = e.GetPosition(sourceCanvas);
        var handle = _selectedMarkupIndex >= 0
            ? GetSelectionHandle(point, GetSelectedBoundsPixels())
            : ResizeHandle.None;

        var targetIndex = handle != ResizeHandle.None
            ? _selectedMarkupIndex
            : FindMarkupAt(point);

        if (targetIndex < 0)
        {
            // Empty page space starts a native PDF text-selection drag.
            _selectedMarkupIndex = -1;
            _selectionDragMode = SelectionDragMode.None;
            DrawSelectionHandles();
            UpdateActionButtons();
            _isTextSelecting = true;
            _textSelectionCanvas = sourceCanvas;
            _textSelectionPageNumber = _activePageViewport?.PageNumber ?? _currentPage;
            _textSelectionStart = point;
            _selectedPdfText = string.Empty;
            _textSelectionCanvas.Children.Clear();
            _textSelectionCanvas.CaptureMouse();
            ReaderStatusText.Text = "Drag across selectable PDF text · Ctrl+C to copy";
            e.Handled = true;

            try
            {
                await EnsurePageTextCharactersAsync(_textSelectionPageNumber);
                if (_isTextSelecting &&
                    ReferenceEquals(_textSelectionCanvas, sender) &&
                    _textSelectionPageNumber == _currentPage &&
                    sender is Canvas selectionCanvas)
                {
                    UpdateTextSelection(Mouse.GetPosition(selectionCanvas));
                }
            }
            catch (Exception ex)
            {
                ReaderStatusText.Text = $"Could not read selectable text on this page: {ex.Message}";
            }

            return;
        }

        _selectedMarkupIndex = targetIndex;
        _selectionOriginalMarkup = CloneMarkup(_markups[targetIndex]);
        _selectionSnapshot = CloneMarkups();
        _selectionDragStart = point;
        _activeResizeHandle = handle;
        _selectionDragMode = handle == ResizeHandle.None
            ? SelectionDragMode.Move
            : SelectionDragMode.Resize;
        _selectionChangedDuringDrag = false;
        UpdateActionButtons();

        SelectionCanvas.CaptureMouse();
        DrawSelectionHandles();

        ReaderStatusText.Text = _selectionDragMode == SelectionDragMode.Resize
            ? "Reshape layer · Drag a selection handle"
            : "Selected layer · Drag to move, or drag a handle to reshape";

        e.Handled = true;
    }

    private void SelectionCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isAreaSelecting)
        {
            if (_areaSelectionCanvas != null &&
                _areaSelectionRectangle != null &&
                ReferenceEquals(sender, _areaSelectionCanvas))
            {
                var areaCurrent = e.GetPosition(_areaSelectionCanvas);
                var bounds = GetDragBounds(_areaSelectionStart, areaCurrent, false);
                _areaSelectionRectangle.Width = Math.Max(1, bounds.Width);
                _areaSelectionRectangle.Height = Math.Max(1, bounds.Height);
                Canvas.SetLeft(_areaSelectionRectangle, bounds.Left);
                Canvas.SetTop(_areaSelectionRectangle, bounds.Top);
            }
            return;
        }

        if (_isTextSelecting)
        {
            if (_textSelectionCanvas != null && ReferenceEquals(sender, _textSelectionCanvas))
                UpdateTextSelection(e.GetPosition(_textSelectionCanvas));
            return;
        }

        if (_activeTool != EditorTool.Select ||
            _selectionDragMode == SelectionDragMode.None ||
            _selectionOriginalMarkup == null ||
            _selectionSnapshot == null ||
            _selectedMarkupIndex < 0 ||
            _session == null)
            return;

        var current = e.GetPosition(SelectionCanvas);
        var pointScale = 72.0 / (96.0 * _session.Zoom);
        var dx = (current.X - _selectionDragStart.X) * pointScale;
        var dy = (current.Y - _selectionDragStart.Y) * pointScale;

        PdfMarkup updated;

        if (_selectionDragMode == SelectionDragMode.Move)
        {
            updated = TranslateMarkup(_selectionOriginalMarkup, dx, dy);
        }
        else
        {
            updated = ResizeMarkup(
                _selectionOriginalMarkup,
                _activeResizeHandle,
                _selectionDragStart,
                current,
                pointScale);
        }

        _markups[_selectedMarkupIndex] = updated;
        _selectionChangedDuringDrag = !MarkupEquals(_selectionOriginalMarkup, updated);

        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
    }

    private void SelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isAreaSelecting && _areaSelectionCanvas != null &&
            _areaSelectionRectangle != null &&
            ReferenceEquals(sender, _areaSelectionCanvas))
        {
            var current = e.GetPosition(_areaSelectionCanvas);
            var bounds = GetDragBounds(_areaSelectionStart, current, false);
            var pageNumber = _areaSelectionPageNumber;
            var selectedRegion = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

            _areaSelectionCanvas.ReleaseMouseCapture();
            _areaSelectionCanvas.Children.Clear();
            _areaSelectionCanvas = null;
            _areaSelectionRectangle = null;
            _isAreaSelecting = false;

            foreach (var viewport in _realizedPageViewports.Values)
            {
                viewport.SelectionLayer.Visibility = _activeTool == EditorTool.Select
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                viewport.SelectionLayer.Cursor = Cursors.Arrow;
            }

            if (_restoreExtractionPanelAfterArea)
                TextExtractionPanel.Visibility = Visibility.Visible;
            _restoreExtractionPanelAfterArea = false;

            e.Handled = true;

            if (selectedRegion.Width < 8 || selectedRegion.Height < 8)
            {
                TextExtractionStatusText.Text = "Area too small · Drag a larger region to extract text.";
                return;
            }

            _ = ExtractSelectedAreaAsync(pageNumber, selectedRegion);
            return;
        }

        if (_isTextSelecting)
        {
            _isTextSelecting = false;
            _textSelectionCanvas?.ReleaseMouseCapture();
            _textSelectionCanvas = null;
            ReaderStatusText.Text = string.IsNullOrWhiteSpace(_selectedPdfText)
                ? "No selectable text in this area · Scanned pages can use Extract Text / OCR"
                : $"Selected {_selectedPdfText.Length:N0} text characters · Press Ctrl+C to copy";
            e.Handled = true;
            return;
        }

        if (_selectionDragMode == SelectionDragMode.None)
            return;

        SelectionCanvas.ReleaseMouseCapture();

        if (_selectionChangedDuringDrag && _selectionSnapshot != null)
        {
            PushUndoSnapshot(_selectionSnapshot);
            _isDirty = true;
            DirtyChanged?.Invoke(this, EventArgs.Empty);
            ReaderStatusText.Text = "Layer reshaped · Move or resize again, undo, or save";
        }

        _selectionDragMode = SelectionDragMode.None;
        _activeResizeHandle = ResizeHandle.None;
        _selectionOriginalMarkup = null;
        _selectionSnapshot = null;
        _selectionChangedDuringDrag = false;

        UpdateActionButtons();
        DrawSelectionHandles();
        e.Handled = true;
    }

    private async Task<IReadOnlyList<PdfTextCharacter>> EnsurePageTextCharactersAsync(int pageNumber)
    {
        if (_pageTextCharacters.TryGetValue(pageNumber, out var cached))
            return cached;

        var session = _session ?? throw new InvalidOperationException("No PDF is open.");
        var requestedZoom = session.Zoom;
        var characters = await Task.Run(() => session.GetPageCharacters(pageNumber));

        // A zoom change replaces PDFium's internal page reader. Do not cache
        // character bounds from the old scale after a zoom operation has completed.
        if (!ReferenceEquals(session, _session) ||
            Math.Abs(session.Zoom - requestedZoom) > 0.001)
            return Array.Empty<PdfTextCharacter>();

        _pageTextCharacters[pageNumber] = characters;
        return characters;
    }

    private void UpdateTextSelection(Point current)
    {
        var selectionCanvas = _textSelectionCanvas;
        if (selectionCanvas == null ||
            !_pageTextCharacters.TryGetValue(_textSelectionPageNumber, out var characters))
            return;

        var selected = PdfTextSelectionBuilder.Select(
            characters,
            new PdfTextSelectionRegion(
                _textSelectionStart.X,
                _textSelectionStart.Y,
                current.X,
                current.Y));

        selectionCanvas.Children.Clear();
        _selectedPdfText = PdfTextSelectionBuilder.BuildText(selected);

        var selectionFill = new SolidColorBrush(Color.FromArgb(105, 209, 37, 52));
        selectionFill.Freeze();

        foreach (var character in selected)
        {
            var width = Math.Max(1, character.Right - character.Left);
            var height = Math.Max(1, character.Bottom - character.Top);
            var highlight = new Rectangle
            {
                Width = width,
                Height = height,
                Fill = selectionFill,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(highlight, character.Left);
            Canvas.SetTop(highlight, character.Top);
            selectionCanvas.Children.Add(highlight);
        }
    }

    private int FindMarkupAt(Point point)
    {
        for (var index = _markups.Count - 1; index >= 0; index--)
        {
            var markup = _markups[index];
            if (markup.PageNumber != _currentPage)
                continue;

            var bounds = MarkupBoundsToPixels(markup);
            const double tolerance = 5;

            if (point.X >= bounds.Left - tolerance &&
                point.X <= bounds.Right + tolerance &&
                point.Y >= bounds.Top - tolerance &&
                point.Y <= bounds.Bottom + tolerance)
            {
                return index;
            }
        }

        return -1;
    }

    private MarkupBounds GetSelectedBoundsPixels()
    {
        if (_selectedMarkupIndex < 0 || _selectedMarkupIndex >= _markups.Count)
            return new MarkupBounds(0, 0, 0, 0);

        return MarkupBoundsToPixels(_markups[_selectedMarkupIndex]);
    }

    private MarkupBounds MarkupBoundsToPixels(PdfMarkup markup)
    {
        var bounds = GetMarkupBounds(markup);
        var scale = (96.0 * (_session?.Zoom ?? 1.0)) / 72.0;

        return new MarkupBounds(
            bounds.Left * scale,
            bounds.Top * scale,
            bounds.Right * scale,
            bounds.Bottom * scale);
    }

    private static MarkupBounds GetMarkupBounds(PdfMarkup markup)
    {
        if (markup.Width > 0.001 || markup.Height > 0.001)
        {
            return new MarkupBounds(
                markup.X,
                markup.Y,
                markup.X + markup.Width,
                markup.Y + markup.Height);
        }

        if (markup.Points.Count > 0)
        {
            return new MarkupBounds(
                markup.Points.Min(point => point.X),
                markup.Points.Min(point => point.Y),
                markup.Points.Max(point => point.X),
                markup.Points.Max(point => point.Y));
        }

        return new MarkupBounds(markup.X, markup.Y, markup.X, markup.Y);
    }

    private static ResizeHandle GetSelectionHandle(Point point, MarkupBounds bounds)
    {
        const double radius = 8;
        var middleX = (bounds.Left + bounds.Right) / 2;
        var middleY = (bounds.Top + bounds.Bottom) / 2;

        var handles = new[]
        {
            (ResizeHandle.TopLeft, new Point(bounds.Left, bounds.Top)),
            (ResizeHandle.Top, new Point(middleX, bounds.Top)),
            (ResizeHandle.TopRight, new Point(bounds.Right, bounds.Top)),
            (ResizeHandle.Right, new Point(bounds.Right, middleY)),
            (ResizeHandle.BottomRight, new Point(bounds.Right, bounds.Bottom)),
            (ResizeHandle.Bottom, new Point(middleX, bounds.Bottom)),
            (ResizeHandle.BottomLeft, new Point(bounds.Left, bounds.Bottom)),
            (ResizeHandle.Left, new Point(bounds.Left, middleY))
        };

        foreach (var (handle, center) in handles)
        {
            if (Math.Abs(point.X - center.X) <= radius &&
                Math.Abs(point.Y - center.Y) <= radius)
                return handle;
        }

        return ResizeHandle.None;
    }

    private void DrawSelectionHandles()
    {
        if (SelectionCanvas == null)
            return;

        SelectionCanvas.Children.Clear();

        if (_activeTool != EditorTool.Select ||
            _selectedMarkupIndex < 0 ||
            _selectedMarkupIndex >= _markups.Count ||
            _markups[_selectedMarkupIndex].PageNumber != _currentPage ||
            _session == null)
            return;

        var bounds = GetSelectedBoundsPixels();
        if (bounds.Width < 1 || bounds.Height < 1)
            return;

        var outline = new Rectangle
        {
            Width = bounds.Width,
            Height = bounds.Height,
            Fill = Brushes.Transparent,
            Stroke = (Brush)FindResource("AccentBrush"),
            StrokeThickness = 1.2,
            StrokeDashArray = new DoubleCollection { 4, 2 },
            IsHitTestVisible = false
        };
        Canvas.SetLeft(outline, bounds.Left);
        Canvas.SetTop(outline, bounds.Top);
        SelectionCanvas.Children.Add(outline);

        const double handleSize = 8;
        var middleX = (bounds.Left + bounds.Right) / 2;
        var middleY = (bounds.Top + bounds.Bottom) / 2;

        var centers = new[]
        {
            new Point(bounds.Left, bounds.Top),
            new Point(middleX, bounds.Top),
            new Point(bounds.Right, bounds.Top),
            new Point(bounds.Right, middleY),
            new Point(bounds.Right, bounds.Bottom),
            new Point(middleX, bounds.Bottom),
            new Point(bounds.Left, bounds.Bottom),
            new Point(bounds.Left, middleY)
        };

        foreach (var center in centers)
        {
            var handle = new Rectangle
            {
                Width = handleSize,
                Height = handleSize,
                Fill = Brushes.White,
                Stroke = (Brush)FindResource("AccentBrush"),
                StrokeThickness = 1.2,
                IsHitTestVisible = false
            };

            Canvas.SetLeft(handle, center.X - handleSize / 2);
            Canvas.SetTop(handle, center.Y - handleSize / 2);
            SelectionCanvas.Children.Add(handle);
        }
    }

    private static PdfMarkup TranslateMarkup(PdfMarkup original, double dx, double dy)
    {
        var bounds = GetMarkupBounds(original);

        var points = original.Points
            .Select(point => new PdfMarkupPoint(point.X + dx, point.Y + dy))
            .ToArray();

        return original with
        {
            X = bounds.Left + dx,
            Y = bounds.Top + dy,
            Width = bounds.Width,
            Height = bounds.Height,
            Points = points
        };
    }

    private PdfMarkup ResizeMarkup(
        PdfMarkup original,
        ResizeHandle handle,
        Point dragStart,
        Point current,
        double pointScale)
    {
        var bounds = GetMarkupBounds(original);
        var startX = dragStart.X * pointScale;
        var startY = dragStart.Y * pointScale;
        var currentX = current.X * pointScale;
        var currentY = current.Y * pointScale;

        var left = bounds.Left;
        var top = bounds.Top;
        var right = bounds.Right;
        var bottom = bounds.Bottom;

        const double minimumSize = 2;

        var horizontalDelta = currentX - startX;
        var verticalDelta = currentY - startY;

        if (handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft)
            left = Math.Min(right - minimumSize, bounds.Left + horizontalDelta);
        if (handle is ResizeHandle.Right or ResizeHandle.TopRight or ResizeHandle.BottomRight)
            right = Math.Max(left + minimumSize, bounds.Right + horizontalDelta);
        if (handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight)
            top = Math.Min(bottom - minimumSize, bounds.Top + verticalDelta);
        if (handle is ResizeHandle.Bottom or ResizeHandle.BottomLeft or ResizeHandle.BottomRight)
            bottom = Math.Max(top + minimumSize, bounds.Bottom + verticalDelta);

        if (IsSquareShape(original.Shape) && original.Kind == PdfMarkupKind.Cover)
        {
            var size = Math.Max(right - left, bottom - top);
            var centerX = handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft
                ? right - size
                : left;
            var centerY = handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight
                ? bottom - size
                : top;

            left = centerX;
            top = centerY;
            right = centerX + size;
            bottom = centerY + size;
        }

        var newBounds = new MarkupBounds(left, top, right, bottom);
        return TransformMarkup(original, bounds, newBounds);
    }

    private static PdfMarkup TransformMarkup(
        PdfMarkup original,
        MarkupBounds oldBounds,
        MarkupBounds newBounds)
    {
        var scaleX = oldBounds.Width > 0.001
            ? newBounds.Width / oldBounds.Width
            : 1.0;
        var scaleY = oldBounds.Height > 0.001
            ? newBounds.Height / oldBounds.Height
            : 1.0;

        var points = original.Points
            .Select(point => new PdfMarkupPoint(
                newBounds.Left + (point.X - oldBounds.Left) * scaleX,
                newBounds.Top + (point.Y - oldBounds.Top) * scaleY))
            .ToArray();

        return original with
        {
            X = newBounds.Left,
            Y = newBounds.Top,
            Width = newBounds.Width,
            Height = newBounds.Height,
            Points = points
        };
    }

    private List<PdfMarkup> CloneMarkups() =>
        _markups.Select(CloneMarkup).ToList();

    private static PdfMarkup CloneMarkup(PdfMarkup markup) =>
        markup with { Points = markup.Points.ToArray() };

    private static bool MarkupEquals(PdfMarkup first, PdfMarkup second)
    {
        return first.PageNumber == second.PageNumber &&
               first.Kind == second.Kind &&
               Math.Abs(first.X - second.X) < 0.001 &&
               Math.Abs(first.Y - second.Y) < 0.001 &&
               Math.Abs(first.Width - second.Width) < 0.001 &&
               Math.Abs(first.Height - second.Height) < 0.001 &&
               first.FillArgb == second.FillArgb &&
               first.BorderArgb == second.BorderArgb &&
               Math.Abs(first.BorderWidth - second.BorderWidth) < 0.001 &&
               first.Shape == second.Shape &&
               Math.Abs(first.PenWidth - second.PenWidth) < 0.001 &&
               first.Points.SequenceEqual(second.Points);
    }

    private static bool MarkupListsEqual(IReadOnlyList<PdfMarkup> first, IReadOnlyList<PdfMarkup> second)
    {
        if (first.Count != second.Count)
            return false;

        for (var index = 0; index < first.Count; index++)
        {
            if (!MarkupEquals(first[index], second[index]))
                return false;
        }

        return true;
    }

    // ---------------------------------------------------------------------
    // Markup layer management and undo history
    // ---------------------------------------------------------------------

    internal void HandlePageSelectionRightClick(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        if (_activeTool != EditorTool.Select || _session == null || _isBusy)
            return;

        ActivatePageViewport(viewport);
        _selectedMarkupIndex = FindMarkupAt(e.GetPosition(viewport.SelectionLayer));
        DrawSelectionHandles();
        UpdateActionButtons();

        ReaderStatusText.Text = _selectedMarkupIndex >= 0
            ? "Annotation selected · Press Delete or right-click to remove"
            : "No annotation at this location";
    }

    internal bool HasSelectedMarkupOnPage(int pageNumber) =>
        _selectedMarkupIndex >= 0 &&
        _selectedMarkupIndex < _markups.Count &&
        _markups[_selectedMarkupIndex].PageNumber == pageNumber;

    internal void DeleteSelectedMarkup()
    {
        if (_isBusy || _activeTool != EditorTool.Select ||
            _selectedMarkupIndex < 0 || _selectedMarkupIndex >= _markups.Count ||
            _markups[_selectedMarkupIndex].PageNumber != _currentPage)
            return;

        var deletedMarkup = _markups[_selectedMarkupIndex];
        _markupHistory.RecordBeforeDelete(CloneMarkups());
        _markups.RemoveAt(_selectedMarkupIndex);

        _selectedMarkupIndex = -1;
        _selectionDragMode = SelectionDragMode.None;
        _selectionOriginalMarkup = null;
        _selectionSnapshot = null;
        _selectionChangedDuringDrag = false;

        MarkDocumentDirty();
        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
        UpdateActionButtons();
        ReaderStatusText.Text = $"{deletedMarkup.Kind} annotation deleted · Ctrl+Z to restore";
    }

    private void DeleteSelectedMarkup_Click(object sender, RoutedEventArgs e) =>
        DeleteSelectedMarkup();

    private void AddMarkup(PdfMarkup markup)
    {
        PushUndoSnapshot();
        _markups.Add(markup);
        _selectedMarkupIndex = _markups.Count - 1;
        MarkDocumentDirty();
        DrawSelectionHandles();
        UpdateActionButtons();
    }

    private void PushUndoSnapshot()
    {
        _markupHistory.RecordBeforeChange(CloneMarkups());
        UpdateActionButtons();
    }

    private void PushUndoSnapshot(List<PdfMarkup> snapshot)
    {
        _markupHistory.RecordSnapshot(snapshot);
        UpdateActionButtons();
    }

    private void MarkDocumentDirty()
    {
        _isDirty = _markupHistory.CanUndo;
        UpdateActionButtons();
        DirtyChanged?.Invoke(this, EventArgs.Empty);

        if (_isDirty)
            ReaderStatusText.Text = "Editable mark layer · Undo, select to reshape, or save to commit";
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!_markupHistory.CanUndo || _isBusy)
            return;

        var previous = _markupHistory.Undo(CloneMarkups());
        if (previous == null)
            return;

        _markups.Clear();
        _markups.AddRange(previous);
        _selectedMarkupIndex = -1;
        _isDirty = _markupHistory.CanUndo;

        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
        UpdateActionButtons();
        DirtyChanged?.Invoke(this, EventArgs.Empty);

        ReaderStatusText.Text = _isDirty
            ? "Last action undone · Earlier unsaved changes remain"
            : "All unsaved annotation changes undone";
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (!_markupHistory.CanRedo || _isBusy)
            return;

        var next = _markupHistory.Redo(CloneMarkups());
        if (next == null)
            return;

        _markups.Clear();
        _markups.AddRange(next);
        _selectedMarkupIndex = -1;
        _isDirty = _markupHistory.CanUndo;

        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
        UpdateActionButtons();
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        ReaderStatusText.Text = "Last annotation action redone";
    }

    private async void ExtractText_Click(object sender, RoutedEventArgs e)
    {
        var wasVisible = TextExtractionPanel.Visibility == Visibility.Visible;
        TextExtractionPanel.Visibility = wasVisible ? Visibility.Collapsed : Visibility.Visible;

        if (!wasVisible && _session != null)
        {
            if (ExtractionScopeComboBox.SelectedIndex == 2)
                BeginAreaSelection();
            else if (string.IsNullOrWhiteSpace(TextExtractionTextBox.Text))
                await RunTextExtractionAsync(forceOcr: false);
        }
    }

    private void CloseTextExtractionPanel_Click(object sender, RoutedEventArgs e)
    {
        CancelAreaSelection();
        Interlocked.Increment(ref _textExtractionRunId);
        _textExtractionCancellation?.Cancel();
        TextExtractionProgressBar.IsIndeterminate = false;
        TextExtractionProgressBar.Visibility = Visibility.Collapsed;
        TextExtractionPanel.Visibility = Visibility.Collapsed;
    }

    private void CancelExtraction_Click(object sender, RoutedEventArgs e)
    {
        if (_isAreaSelecting)
            CancelAreaSelection();

        _textExtractionCancellation?.Cancel();
        CancelExtractionButton.IsEnabled = false;
        TextExtractionStatusText.Text = "Cancelling OCR operation...";
    }

    private async void RunExtraction_Click(object sender, RoutedEventArgs e)
    {
        if (ExtractionScopeComboBox.SelectedIndex == 2)
        {
            BeginAreaSelection();
            return;
        }

        await RunTextExtractionAsync(forceOcr: false);
    }

    private async void ForceOcr_Click(object sender, RoutedEventArgs e)
    {
        if (ExtractionScopeComboBox.SelectedIndex == 2)
        {
            BeginAreaSelection();
            return;
        }

        await RunTextExtractionAsync(forceOcr: true);
    }

    private async void ExtractionScope_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TextExtractionPanel.Visibility != Visibility.Visible ||
            !IsLoaded ||
            _session == null)
            return;

        if (ExtractionScopeComboBox.SelectedIndex == 2)
        {
            BeginAreaSelection();
            return;
        }

        await RunTextExtractionAsync(forceOcr: false);
    }

    private async Task RunTextExtractionAsync(bool forceOcr)
    {
        if (_session == null || _isBusy)
            return;

        if (ExtractionScopeComboBox.SelectedIndex == 2)
        {
            BeginAreaSelection();
            return;
        }

        var session = _session;
        var sourcePath = FilePath;
        var requestedPages = ExtractionScopeComboBox.SelectedIndex == 1
            ? Enumerable.Range(1, session.PageCount).ToArray()
            : new[] { _currentPage };
        var runId = Interlocked.Increment(ref _textExtractionRunId);

        _textExtractionCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _textExtractionCancellation = cancellation;

        TextExtractionPanel.Visibility = Visibility.Visible;
        TextExtractionTextBox.Clear();
        TextExtractionProgressBar.Value = 0;
        TextExtractionProgressBar.IsIndeterminate = false;
        TextExtractionProgressBar.Visibility = Visibility.Visible;
        TextExtractionStatusText.Text = forceOcr
            ? "Running local OCR at 300 DPI..."
            : "Checking embedded PDF text...";
        CancelExtractionButton.Visibility = Visibility.Visible;
        CancelExtractionButton.IsEnabled = true;
        RunExtractionButtonState(false);

        var progress = new Progress<PdfTextExtractionProgress>(update =>
        {
            if (cancellation.IsCancellationRequested ||
                runId != Volatile.Read(ref _textExtractionRunId))
                return;

            var inOcrStage =
                update.Stage.StartsWith("Rendering page", StringComparison.OrdinalIgnoreCase) ||
                update.Stage.StartsWith("Running Windows OCR", StringComparison.OrdinalIgnoreCase);

            TextExtractionProgressBar.IsIndeterminate = inOcrStage;
            if (!inOcrStage)
            {
                TextExtractionProgressBar.Value = update.TotalPages == 0
                    ? 0
                    : update.CompletedPages * 100.0 / update.TotalPages;
            }

            TextExtractionStatusText.Text = update.Stage;
        });

        try
        {
            var result = await Task.Run(
                () => _textExtractionService.ExtractPagesAsync(
                    sourcePath,
                    requestedPages,
                    forceOcr,
                    progress,
                    cancellation.Token),
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            if (runId != Volatile.Read(ref _textExtractionRunId))
                return;

            TextExtractionTextBox.Text = result.Text;
            TextExtractionProgressBar.IsIndeterminate = false;
            TextExtractionProgressBar.Value = 100;
            TextExtractionStatusText.Text =
                $"Complete · {result.NativePages} native · {result.OcrPages} OCR · {result.TotalPages} page(s) · Offline";

            if (string.IsNullOrWhiteSpace(result.Text))
                TextExtractionStatusText.Text += " · No readable text found";
        }
        catch (OperationCanceledException)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = "Extraction cancelled.";
        }
        catch (Exception ex)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = ex.Message;
        }
        finally
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
            {
                TextExtractionProgressBar.IsIndeterminate = false;
                TextExtractionProgressBar.Visibility = Visibility.Collapsed;
                CancelExtractionButton.Visibility = Visibility.Collapsed;
                RunExtractionButtonState(true);
            }

            if (ReferenceEquals(_textExtractionCancellation, cancellation))
                _textExtractionCancellation = null;

            cancellation.Dispose();
        }
    }

    private void RunExtractionButtonState(bool enabled)
    {
        RunExtractionButton.IsEnabled = enabled;
        ForceOcrButton.IsEnabled = enabled;
        CopyExtractedTextButton.IsEnabled = enabled;
        TextExtractionTextBox.IsEnabled = true;
        ExtractionScopeComboBox.IsEnabled = enabled;
        CancelExtractionButton.IsEnabled = !enabled;
    }

    private async void CopyExtractedText_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TextExtractionTextBox.Text))
        {
            TextExtractionStatusText.Text = "There is no extracted text to copy yet.";
            return;
        }

        try
        {
            Clipboard.SetText(TextExtractionTextBox.Text);
            CopyExtractedTextButton.Content = "Copied!";
            TextExtractionStatusText.Text = "Text copied to the Windows clipboard.";
            await Task.Delay(1100);

            if (CopyExtractedTextButton.Content?.ToString() == "Copied!")
                CopyExtractedTextButton.Content = "Copy Text";
        }
        catch (Exception ex)
        {
            TextExtractionStatusText.Text = $"Could not copy text: {ex.Message}";
        }
    }

    private void ExportExtractedText_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TextExtractionTextBox.Text))
        {
            TextExtractionStatusText.Text = "Extract text before exporting a .txt file.";
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export extracted PDF text",
            Filter = "Text files (*.txt)|*.txt",
            DefaultExt = ".txt",
            AddExtension = true,
            FileName = $"{Path.GetFileNameWithoutExtension(FilePath)}-text.txt"
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, TextExtractionTextBox.Text, new UTF8Encoding(false));
            TextExtractionStatusText.Text = $"Exported text · {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            TextExtractionStatusText.Text = $"Could not export text: {ex.Message}";
        }
    }

    private void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        ToggleCurrentPageBookmark();
    }

    // ---------------------------------------------------------------------
    // Saving
    // ---------------------------------------------------------------------

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        await SaveToPathAsync(FilePath, isSaveAs: false);
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _isBusy)
            return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save PDF As",
            FileName = Path.GetFileName(FilePath),
            InitialDirectory = Path.GetDirectoryName(FilePath),
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = ThemeManager.ConfirmBeforeOverwrite,
            CheckPathExists = true
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        await SaveToPathAsync(dialog.FileName, isSaveAs: true);
    }

    private async void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _isBusy)
            return;

        const double previewZoom = 0.75; // 72 DPI for lightweight preview.
        const double printZoom = 2.5;    // 240 DPI only after Print is confirmed.
        var markupSnapshot = ThemeManager.IncludeAnnotationsInPrint
            ? CloneMarkups()
            : new List<PdfMarkup>();
        string? temporaryPdfPath = null;

        SetBusy(true, "Preparing print workspace...");

        try
        {
            var printSourcePath = FilePath;
            if (markupSnapshot.Count > 0 || _hasFormEdits)
            {
                temporaryPdfPath = Path.Combine(
                    Path.GetTempPath(),
                    $"PPS-Print-{Guid.NewGuid():N}.pdf");

                var printFormValues = _hasFormEdits
                    ? new Dictionary<string, string>(_formValues, StringComparer.Ordinal)
                    : null;
                await Task.Run(() => _session.SaveWithMarkups(
                    temporaryPdfPath,
                    markupSnapshot,
                    printFormValues));

                printSourcePath = temporaryPdfPath;
            }

            var pageRotations = _session.GetPageRotationsSnapshot();
            var pageSizes = await Task.Run(() =>
            {
                using var metadataSession = CreateDocumentSession(
                    printSourcePath,
                    pageRotations,
                    renderDpi: 96.0);
                metadataSession.SetZoom(1.0);

                var sizes = new List<Size>(metadataSession.PageCount);
                for (var pageNumber = 1; pageNumber <= metadataSession.PageCount; pageNumber++)
                {
                    var dimensions = metadataSession.GetPageDimensions(
                        pageNumber,
                        applyRotation: true);
                    sizes.Add(new Size(dimensions.Width, dimensions.Height));
                }

                return sizes;
            });

            Func<IReadOnlyList<int>, double, CancellationToken, Task<IReadOnlyDictionary<int, BitmapSource>>> renderPagesAsync =
                (pageNumbers, zoom, cancellationToken) => Task.Run<IReadOnlyDictionary<int, BitmapSource>>(() =>
                {
                    using var renderSession = CreateDocumentSession(
                        printSourcePath,
                        pageRotations,
                        renderDpi: 96.0);
                    renderSession.SetZoom(zoom);

                    var bitmaps = new Dictionary<int, BitmapSource>();
                    foreach (var pageNumber in pageNumbers)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var renderedPage = renderSession.RenderPage(pageNumber, applyRotation: true);
                        var bitmap = BitmapSource.Create(
                            renderedPage.PixelWidth,
                            renderedPage.PixelHeight,
                            96,
                            96,
                            PixelFormats.Bgra32,
                            null,
                            renderedPage.BgraPixels,
                            renderedPage.Stride);
                        bitmap.Freeze();
                        bitmaps.Add(pageNumber, bitmap);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    return bitmaps;
                }, cancellationToken);

            var printWindow = new PdfPrintPreviewWindow(
                pageSizes,
                Path.GetFileName(FilePath),
                _currentPage,
                renderPagesAsync,
                previewZoom,
                printZoom)
            {
                Owner = Window.GetWindow(this)
            };

            if (printWindow.ShowDialog() != true || !printWindow.PrintRequested)
            {
                SetBusy(false, "Print preview closed · No print job was sent");
                return;
            }

            var selectedQueue = printWindow.SelectedPrinter
                ?? throw new InvalidOperationException("No printer was selected.");
            var selectedTicket = printWindow.SelectedPrintTicket
                ?? throw new InvalidOperationException("The selected printer settings are unavailable.");
            var selectedDocument = printWindow.SelectedDocument
                ?? throw new InvalidOperationException("The print document could not be prepared.");

            selectedQueue.Refresh();
            var documentWriter = PrintQueue.CreateXpsDocumentWriter(selectedQueue);
            documentWriter.Write(selectedDocument.DocumentPaginator, selectedTicket);

            SetBusy(false, $"Print job sent · {selectedDocument.Pages.Count} page(s)");
        }
        catch (OperationCanceledException)
        {
            SetBusy(false, "Print preview cancelled");
        }
        catch (Exception ex)
        {
            ShowReaderError("PPS could not print this PDF.", ex);
            SetBusy(false, "Print failed · PDF file unchanged");
        }
        finally
        {
            if (temporaryPdfPath != null)
            {
                try
                {
                    if (File.Exists(temporaryPdfPath))
                        File.Delete(temporaryPdfPath);
                }
                catch
                {
                    // Temporary print copies are cleaned up on a best-effort basis.
                }
            }

            UpdateActionButtons();
        }
    }

    private async Task SaveToPathAsync(string destinationPath, bool isSaveAs)
    {
        var hasPendingEdits = _isDirty && (_markups.Count > 0 || _hasFormEdits);

        if (_session == null || _isBusy || (!hasPendingEdits && !isSaveAs))
            return;

        var sourcePath = FilePath;
        var destinationFullPath = Path.GetFullPath(destinationPath);
        var destinationIsCurrentFile = string.Equals(
            Path.GetFullPath(sourcePath),
            destinationFullPath,
            StringComparison.OrdinalIgnoreCase);

        if (!hasPendingEdits && destinationIsCurrentFile)
        {
            ReaderStatusText.Text = "This is already the current PDF file · No changes to save";
            return;
        }

        // Save As already has a destination/overwrite confirmation in the native
        // file dialog. Do not ask the user to confirm the same copy a second time.
        // Keep the safety confirmation for in-place Save, which replaces the source.
        if (hasPendingEdits && !isSaveAs)
        {
            const string prompt =
                "Save the annotation layers and filled form values into the current PDF? This updates the original file. " +
                "Existing digital signatures may become invalid. Cover patches are visual overlays, not secure redaction.";

            var confirmed = StudioDialogService.Confirm(
                Window.GetWindow(this),
                "Save PDF changes",
                prompt,
                "Save changes",
                "Cancel");

            if (!confirmed)
                return;
        }

        var destinationDirectory = Path.GetDirectoryName(destinationFullPath);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            ShowReaderError("The destination folder is invalid.", new IOException("A destination folder could not be determined."));
            return;
        }

        Directory.CreateDirectory(destinationDirectory);

        var temporaryPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileNameWithoutExtension(destinationFullPath)}.{Guid.NewGuid():N}.pps-tmp.pdf");

        var snapshot = CloneMarkups();
        var formValuesSnapshot = _hasFormEdits
            ? new Dictionary<string, string>(_formValues, StringComparer.Ordinal)
            : null;
        var pageRotations = _session.GetPageRotationsSnapshot();

        SetBusy(true, isSaveAs
            ? "Creating your PDF copy..."
            : "Saving annotation layers into the PDF...");

        try
        {
            if (snapshot.Count > 0 || formValuesSnapshot is { Count: > 0 })
            {
                await Task.Run(() => _session!.SaveWithMarkups(
                    temporaryPath,
                    snapshot,
                    formValuesSnapshot));
            }
            else
            {
                // Save As without edits should be a byte-for-byte copy, not a needless PDF rewrite.
                await Task.Run(() => File.Copy(sourcePath, temporaryPath, overwrite: true));
            }

            if (destinationIsCurrentFile)
            {
                _session.Dispose();
                _session = null;
            }

            File.Move(temporaryPath, destinationFullPath, overwrite: true);

            if (!destinationIsCurrentFile)
            {
                _session?.Dispose();
                _session = null;
            }

            if (!destinationIsCurrentFile)
            {
                FilePath = destinationFullPath;
                FilePathChanged?.Invoke(this, EventArgs.Empty);
            }

            _session = await Task.Run(() => CreateDocumentSession(FilePath, pageRotations));

            _markups.Clear();
            _markupHistory.Clear();
            _pageTextCharacters.Clear();
            _selectedPdfText = string.Empty;
            _selectedMarkupIndex = -1;
            _hasFormEdits = false;
            _isDirty = false;
            _formFields.Clear();
            _formFields.AddRange(await Task.Run(() => _session.GetFormFields()));
            _formValues.Clear();
            foreach (var fieldGroup in _formFields.GroupBy(field => field.Name, StringComparer.Ordinal))
                _formValues[fieldGroup.Key] = fieldGroup.First().Value;

            var pageNumber = Math.Clamp(_currentPage, 1, _session.PageCount);
            _currentPage = pageNumber;
            var page = await Task.Run(() => _session.RenderPage(_currentPage));
            DisplayPage(page);

            SetBusy(false, isSaveAs
                ? $"Saved PDF copy · {Path.GetFileName(FilePath)}"
                : "Saved into the current PDF · Offline");

            DirtyChanged?.Invoke(this, EventArgs.Empty);
            DocumentSaved?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            if (_session == null && File.Exists(FilePath))
            {
                try
                {
                    _session = await Task.Run(() => CreateDocumentSession(FilePath, pageRotations));
                    var pageNumber = Math.Clamp(_currentPage, 1, _session.PageCount);
                    _currentPage = pageNumber;
                    var restoredPage = await Task.Run(() => _session.RenderPage(_currentPage));
                    DisplayPage(restoredPage);
                }
                catch
                {
                    // Retain the original error and preserve the last known document path.
                }
            }

            ShowReaderError(
                isSaveAs
                    ? "Could not create the new PDF copy. The original PDF has been kept."
                    : "Could not save changes into this PDF. The original PDF has been kept where possible.",
                ex);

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
                // Best-effort temporary-file cleanup.
            }

            UpdateActionButtons();
        }
    }

    // ---------------------------------------------------------------------
    // Display and visual state
    // ---------------------------------------------------------------------

    private void DrawMarkupsForCurrentPage() =>
        DrawMarkupsForPage(_currentPage, AnnotationCanvas);

    private void DrawMarkupsForPage(int pageNumber, Canvas targetCanvas)
    {
        if (_session == null)
            return;

        targetCanvas.Children.Clear();
        var pixelScale = (96.0 * _session.Zoom) / 72.0;
        var drawOrder = 0;

        foreach (var markup in PdfMarkupRenderOrder.Order(
                     _markups.Where(item => item.PageNumber == pageNumber)))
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

                Canvas.SetZIndex(line, drawOrder++);
                targetCanvas.Children.Add(line);
                continue;
            }

            if (markup.Kind == PdfMarkupKind.CoverPen)
            {
                var polygon = new Polygon
                {
                    Fill = new SolidColorBrush(fillColor),
                    Stroke = markup.BorderWidth > 0
                        ? new SolidColorBrush(borderColor)
                        : Brushes.Transparent,
                    StrokeThickness = borderThickness,
                    StrokeLineJoin = PenLineJoin.Round
                };

                foreach (var point in markup.Points)
                    polygon.Points.Add(new Point(point.X * pixelScale, point.Y * pixelScale));

                Canvas.SetZIndex(polygon, drawOrder++);
                targetCanvas.Children.Add(polygon);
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
            Canvas.SetZIndex(visual, drawOrder++);
            targetCanvas.Children.Add(visual);
        }
    }

    private void SampleColourAt(Point point)
    {
        var page = _renderedPage;
        if (page == null)
            return;

        var rasterScaleX = page.PixelWidth / Math.Max(1.0, page.LayoutWidthDip);
        var rasterScaleY = page.PixelHeight / Math.Max(1.0, page.LayoutHeightDip);
        var x = Math.Clamp((int)Math.Round(point.X * rasterScaleX), 0, page.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Round(point.Y * rasterScaleY), 0, page.PixelHeight - 1);
        var offset = checked(y * page.Stride + x * 4);

        if (offset < 0 || offset + 3 >= page.BgraPixels.Length)
            return;

        var sampled = Color.FromRgb(
            page.BgraPixels[offset + 2],
            page.BgraPixels[offset + 1],
            page.BgraPixels[offset]);

        if (_sampleTarget == SampleTarget.CoverFill)
        {
            _coverFillColor = sampled;
            ReaderStatusText.Text = $"Sampled cover fill · {ToHex(sampled)}";
        }
        else if (_sampleTarget == SampleTarget.CoverBorder)
        {
            _coverBorderColor = sampled;
            ReaderStatusText.Text = $"Sampled cover border · {ToHex(sampled)}";
        }

        _sampleTarget = SampleTarget.None;
        AnnotationCanvas.Cursor = _activeTool == EditorTool.Select ? Cursors.Arrow : Cursors.Cross;
        UpdateColourButtons();
    }

    private void ClearDraftShapes()
    {
        _draftHighlight = null;
        _draftCoverShape = null;
        _draftPenLine = null;
        _draftCoverPolygon = null;
    }

    private static (int Width, int Height, int RotationDegrees)[] ReadPageDimensions(PdfDocumentSession session)
    {
        var values = new (int Width, int Height, int RotationDegrees)[session.PageCount];
        for (var page = 1; page <= session.PageCount; page++)
        {
            var sourceSize = session.GetPageDimensions(page, applyRotation: false);
            values[page - 1] = (sourceSize.Width, sourceSize.Height, session.GetPageRotation(page));
        }
        return values;
    }

    private void SetPageGeometry((int Width, int Height, int RotationDegrees)[] dimensions)
    {
        _pageItems.Clear();
        _pageTopOffsets.Clear();
        var top = 0.0;

        foreach (var size in dimensions)
        {
            _pageTopOffsets.Add(top);
            var item = new PdfPageItem(
                _pageItems.Count + 1,
                size.Width,
                size.Height,
                size.RotationDegrees);
            _pageItems.Add(item);
            top += item.PixelHeight + 18.0; // 16px gap plus 2px border.
        }
    }

    private double GetPageTopOffset(int pageNumber)
    {
        var index = pageNumber - 1;
        return index >= 0 && index < _pageTopOffsets.Count ? _pageTopOffsets[index] : 0;
    }

    private int FindFirstPageAtOffset(double offset)
    {
        var low = 0;
        var high = _pageItems.Count - 1;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            var bottom = GetPageTopOffset(middle + 1) + 8 + _pageItems[middle].PixelHeight;
            if (bottom <= offset) low = middle + 1;
            else high = middle;
        }
        return Math.Clamp(low + 1, 1, Math.Max(1, _pageItems.Count));
    }

    internal void RegisterPageViewport(PdfPageViewport viewport)
    {
        if (viewport.PageNumber < 1 || viewport.PageNumber > PageCount) return;

        _realizedPageViewports[viewport.PageNumber] = viewport;
        viewport.SelectionLayer.Visibility = _activeTool == EditorTool.Select
            ? Visibility.Visible : Visibility.Collapsed;
        viewport.MarkupCanvas.Cursor = _activeTool switch
        {
            EditorTool.Select => Cursors.Arrow,
            EditorTool.Pen => Cursors.Pen,
            _ => Cursors.Cross
        };

        if (_pageBitmapCache.TryGetValue(viewport.PageNumber, out var cached))
        {
            TouchPageCache(viewport.PageNumber);
            ApplyPageToViewport(viewport, cached);
        }
        else
        {
            _ = EnsurePageRenderedAsync(viewport.PageNumber);
            DrawMarkupsForPage(viewport.PageNumber, viewport.MarkupCanvas);
        }

        if (viewport.PageNumber == _currentPage)
            ActivatePageViewport(viewport);
    }

    internal void UnregisterPageViewport(PdfPageViewport viewport)
    {
        if (_realizedPageViewports.TryGetValue(viewport.PageNumber, out var current) &&
            ReferenceEquals(current, viewport))
            _realizedPageViewports.Remove(viewport.PageNumber);

        if (ReferenceEquals(_activePageViewport, viewport))
        {
            _activePageViewport = null;
            _renderedPage = null;
        }
    }

    internal void PageViewportPageNumberChanged(PdfPageViewport viewport, int oldPage, int newPage)
    {
        if (_realizedPageViewports.TryGetValue(oldPage, out var existing) &&
            ReferenceEquals(existing, viewport))
            _realizedPageViewports.Remove(oldPage);

        if (newPage > 0 && newPage <= PageCount)
            RegisterPageViewport(viewport);
    }

    internal void ActivatePageViewport(PdfPageViewport viewport)
    {
        if (_session == null || viewport.PageNumber < 1 || viewport.PageNumber > PageCount) return;

        _activePageViewport = viewport;
        var changed = _currentPage != viewport.PageNumber;
        _currentPage = viewport.PageNumber;
        _renderedPage = viewport.RenderedPage ??
            (_pageBitmapCache.TryGetValue(_currentPage, out var cached) ? cached : null);

        if (changed)
        {
            _selectedMarkupIndex = -1;
            _selectedPdfText = string.Empty;
            SelectionCanvas.Children.Clear();
            ThemeManager.RecordLastPage(FilePath, _currentPage);
            UpdateCurrentPageToolbar();
            DrawSelectionHandles();
        }
    }

    internal void HandlePageAnnotationMouseDown(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        ActivatePageViewport(viewport);
        AnnotationCanvas_MouseLeftButtonDown(viewport.MarkupCanvas, e);
    }
    internal void HandlePageAnnotationMouseMove(PdfPageViewport viewport, MouseEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        AnnotationCanvas_MouseMove(viewport.MarkupCanvas, e);
    }
    internal void HandlePageAnnotationMouseUp(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        AnnotationCanvas_MouseLeftButtonUp(viewport.MarkupCanvas, e);
    }
    internal void HandlePageSelectionMouseDown(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        ActivatePageViewport(viewport);
        SelectionCanvas_MouseLeftButtonDown(viewport.SelectionLayer, e);
    }
    internal void HandlePageSelectionMouseMove(PdfPageViewport viewport, MouseEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        SelectionCanvas_MouseMove(viewport.SelectionLayer, e);
    }
    internal void HandlePageSelectionMouseUp(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        SelectionCanvas_MouseLeftButtonUp(viewport.SelectionLayer, e);
    }

    private async Task<PdfRenderedPage?> EnsurePageRenderedAsync(int pageNumber)
    {
        if (_session == null || _isDisposed || pageNumber < 1 || pageNumber > PageCount) return null;

        if (_pageBitmapCache.TryGetValue(pageNumber, out var cached))
        {
            TouchPageCache(pageNumber);
            if (_realizedPageViewports.TryGetValue(pageNumber, out var realized))
                ApplyPageToViewport(realized, cached);
            return cached;
        }

        if (!_pageRenderTasks.TryGetValue(pageNumber, out var task))
        {
            var session = _session;
            var generation = _renderGeneration;
            task = RenderPageIntoCacheAsync(session, pageNumber, generation);
            _pageRenderTasks[pageNumber] = task;
        }

        return await task;
    }

    private async Task<PdfRenderedPage?> RenderPageIntoCacheAsync(
        PdfDocumentSession session, int pageNumber, int generation)
    {
        try
        {
            var page = await Task.Run(() => session.RenderPage(pageNumber));
            if (_isDisposed || !ReferenceEquals(session, _session) || generation != _renderGeneration)
                return null;

            CacheRenderedPage(page);
            if (_realizedPageViewports.TryGetValue(pageNumber, out var viewport))
                ApplyPageToViewport(viewport, page);
            return page;
        }
        catch (Exception ex)
        {
            if (pageNumber == _currentPage && !_isDisposed)
                ReaderStatusText.Text = $"Could not render page {pageNumber}: {ex.Message}";
            return null;
        }
        finally
        {
            _pageRenderTasks.Remove(pageNumber);
            if (generation != _renderGeneration && IsPageVisible(pageNumber) && !_isDisposed)
                _ = Dispatcher.BeginInvoke(new Action(() => _ = EnsurePageRenderedAsync(pageNumber)));
        }
    }

    private void CacheRenderedPage(PdfRenderedPage page)
    {
        _pageBitmapCache[page.PageNumber] = page;
        TouchPageCache(page.PageNumber);
        TrimPageBitmapCache();
    }

    private void TouchPageCache(int pageNumber)
    {
        if (_pageCacheNodes.TryGetValue(pageNumber, out var previous))
            _pageCacheLru.Remove(previous);
        _pageCacheNodes[pageNumber] = _pageCacheLru.AddLast(pageNumber);
    }

    private void TrimPageBitmapCache()
    {
        while (_pageBitmapCache.Count > MaximumCachedPageBitmaps)
        {
            var node = _pageCacheLru.First;
            while (node != null && IsPageVisible(node.Value))
                node = node.Next;
            if (node == null) break;

            var pageNumber = node.Value;
            _pageCacheLru.Remove(node);
            _pageCacheNodes.Remove(pageNumber);
            _pageBitmapCache.Remove(pageNumber);
            if (_realizedPageViewports.TryGetValue(pageNumber, out var viewport))
                viewport.ClearRenderedPage();
        }
    }

    private void ClearPageBitmapCache()
    {
        _renderGeneration++;
        _pageBitmapCache.Clear();
        _pageCacheNodes.Clear();
        _pageCacheLru.Clear();
        foreach (var viewport in _realizedPageViewports.Values)
            viewport.ClearRenderedPage();
        _activePageViewport = null;
        _renderedPage = null;
    }

    private void ApplyPageToViewport(PdfPageViewport viewport, PdfRenderedPage page)
    {
        var session = _session;
        viewport.SetRenderedPage(page, session?.GetPageRotation(page.PageNumber) ?? 0);
        DrawMarkupsForPage(page.PageNumber, viewport.MarkupCanvas);
        DrawSearchHighlightsForPage(page.PageNumber, viewport.SearchHighlightLayer);
        viewport.SetFormFields(
            _formFields.Where(field => field.PageNumber == page.PageNumber).ToArray(),
            session?.Zoom ?? 1.0,
            _formValues,
            OnFormFieldChanged);

        if (session != null && _pageLinks.TryGetValue(page.PageNumber, out var links))
            viewport.SetLinks(links, session.Zoom);

        if (page.PageNumber == _currentPage)
        {
            _activePageViewport = viewport;
            _renderedPage = page;
            DrawSelectionHandles();
        }
    }

    private bool IsPageVisible(int pageNumber)
    {
        if (_pageItems.Count == 0 || PageScrollViewer.ViewportHeight <= 0)
            return pageNumber == _currentPage;
        var top = PageScrollViewer.VerticalOffset;
        var bottom = top + PageScrollViewer.ViewportHeight;
        var pageTop = GetPageTopOffset(pageNumber) + 8;
        var pageBottom = pageTop + _pageItems[pageNumber - 1].PixelHeight;
        return pageBottom > top && pageTop < bottom;
    }

    private (int First, int Last) GetVisiblePageRange()
    {
        if (_pageItems.Count == 0 || PageScrollViewer.ViewportHeight <= 0)
            return (_currentPage, _currentPage);

        var top = PageScrollViewer.VerticalOffset;
        var bottom = top + PageScrollViewer.ViewportHeight;
        var first = FindFirstPageAtOffset(top);
        var last = first;
        for (var page = first; page <= _pageItems.Count; page++)
        {
            var pageTop = GetPageTopOffset(page) + 8;
            if (pageTop >= bottom) break;
            if (pageTop + _pageItems[page - 1].PixelHeight > top) last = page;
        }
        return (first, last);
    }

    private void RequestVisiblePageRenders()
    {
        if (_session == null || _pageItems.Count == 0) return;
        var (first, last) = GetVisiblePageRange();
        for (var page = Math.Max(1, first - 1); page <= Math.Min(PageCount, last + 1); page++)
            _ = EnsurePageRenderedAsync(page);
        TrimPageBitmapCache();
    }

    private void PageScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_session == null || _pageItems.Count == 0) return;
        UpdateCurrentPageFromViewport();
        RequestVisiblePageRenders();
    }

    private void UpdateCurrentPageFromViewport()
    {
        if (_pageItems.Count == 0 || PageScrollViewer.ViewportHeight <= 0) return;

        var viewportTop = PageScrollViewer.VerticalOffset;
        var viewportBottom = viewportTop + PageScrollViewer.ViewportHeight;
        var first = FindFirstPageAtOffset(viewportTop);
        var bestPage = first;
        var bestVisible = -1.0;

        for (var page = first; page <= _pageItems.Count; page++)
        {
            var pageTop = GetPageTopOffset(page) + 8;
            if (pageTop >= viewportBottom) break;
            var pageBottom = pageTop + _pageItems[page - 1].PixelHeight;
            var visible = Math.Max(0, Math.Min(pageBottom, viewportBottom) - Math.Max(pageTop, viewportTop));
            if (visible > bestVisible) { bestVisible = visible; bestPage = page; }
        }

        if (bestPage < 1 || bestPage > PageCount || _currentPage == bestPage) return;
        _currentPage = bestPage;
        _selectedMarkupIndex = -1;
        ThemeManager.RecordLastPage(FilePath, _currentPage);

        if (_realizedPageViewports.TryGetValue(_currentPage, out var active))
        {
            _activePageViewport = active;
            _renderedPage = active.RenderedPage ??
                (_pageBitmapCache.TryGetValue(_currentPage, out var cached) ? cached : null);
        }
        else
        {
            _activePageViewport = null;
            _renderedPage = _pageBitmapCache.TryGetValue(_currentPage, out var cached) ? cached : null;
        }

        UpdateCurrentPageToolbar();
        DrawSelectionHandles();
    }

    private void UpdateCurrentPageToolbar()
    {
        if (!PageNumberInput.IsKeyboardFocusWithin)
            PageNumberInput.Text = _currentPage.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PageCountText.Text = PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PageNumberInput.IsEnabled = !_isBusy && _session != null;
        PreviousPageButton.IsEnabled = !_isBusy && _currentPage > 1;
        NextPageButton.IsEnabled = !_isBusy && _currentPage < PageCount;
        ZoomText.Text = $"{(_session?.Zoom ?? 1.0):P0}";
        UpdatePageBookmarkButton();
    }

    private void DisplayPage(PdfRenderedPage page)
    {
        CacheRenderedPage(page);
        if (_realizedPageViewports.TryGetValue(page.PageNumber, out var viewport))
            ApplyPageToViewport(viewport, page);
        if (page.PageNumber == _currentPage)
        {
            _renderedPage = page;
            UpdateCurrentPageToolbar();
            if (!_isDirty)
                ReaderStatusText.Text = $"{page.PixelWidth:N0} × {page.PixelHeight:N0} px · Offline";
            UpdateActionButtons();
        }
    }

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;

        PreviousPageButton.IsEnabled = !busy && _currentPage > 1;
        NextPageButton.IsEnabled = !busy && _currentPage < (_session?.PageCount ?? 0);
        PageNumberInput.IsEnabled = !busy && _session != null;
        if (!PageNumberInput.IsKeyboardFocusWithin)
            PageNumberInput.Text = _session == null ? string.Empty : _currentPage.ToString();
        PageCountText.Text = _session?.PageCount.ToString() ?? string.Empty;
        ZoomOutButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) > PdfDocumentSession.MinimumZoom;
        ZoomInButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) < PdfDocumentSession.MaximumZoom;

        UpdateActionButtons();
        ReaderStatusText.Text = status;
    }

    private void UpdateActionButtons()
    {
        if (SaveButton == null || UndoButton == null || RedoButton == null)
            return;

        UndoButton.IsEnabled = !_isBusy && _markupHistory.CanUndo;
        RedoButton.IsEnabled = !_isBusy && _markupHistory.CanRedo;
        DeleteSelectedMarkupButton.IsEnabled =
            !_isBusy && _activeTool == EditorTool.Select && HasSelectedMarkupOnPage(_currentPage);
        TextExtractionButton.IsEnabled = !_isBusy && _session != null;
        SaveButton.IsEnabled = !_isBusy && _isDirty && (_markups.Count > 0 || _hasFormEdits);
        SaveDirtyDot.Visibility = _isDirty ? Visibility.Visible : Visibility.Collapsed;
        SaveAsButton.IsEnabled = !_isBusy;
    }

    private void ShowReaderError(string heading, Exception exception)
    {
        StudioDialogService.ShowToast(
            Window.GetWindow(this),
            $"{heading} {exception.Message}",
            StudioNotificationKind.Error,
            duration: TimeSpan.FromSeconds(7));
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
        DetachDpiChangeListener();
        Interlocked.Increment(ref _dpiRefreshGeneration);
        Interlocked.Increment(ref _textExtractionRunId);
        Interlocked.Increment(ref _searchRunId);
        _searchCancellation?.Cancel();
        _textExtractionCancellation?.Cancel();
        _textSelectionCanvas?.ReleaseMouseCapture();
        _textSelectionCanvas = null;
        _pageTextCharacters.Clear();
        _markupHistory.Clear();
        _session?.Dispose();
        _session = null;
        _renderedPage = null;
        GC.SuppressFinalize(this);
    }
}
