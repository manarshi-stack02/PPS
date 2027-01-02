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
using PPS.App.Controls;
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
        TextSelect,
        BoxSelect,
        Highlight,
        Pen,
        Cover
    }

    private enum RegionSelectionDragMode
    {
        None,
        Create,
        Move,
        Resize
    }

    private enum TextMarkupAction
    {
        Highlight,
        Underline,
        Strikethrough
    }

    private enum SampleTarget
    {
        None,
        CoverFill,
        CoverBorder,
        Pen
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

    private enum SelectedMarkupColorTarget
    {
        Primary,
        CoverFill,
        CoverBorder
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
    private Canvas? _selectedPdfTextCanvas;
    private Point _textSelectionStart;
    private int _textSelectionPageNumber;
    private int _selectedPdfTextPageNumber;
    private IReadOnlyList<PdfTextCharacter> _selectedPdfCharacters = Array.Empty<PdfTextCharacter>();
    private string _selectedPdfText = string.Empty;
    private Popup? _selectionActionPopup;
    private StackPanel? _selectionActionItemsPanel;
    private TextBlock? _selectionActionPopupTitle;

    private RegionSelectionDragMode _boxSelectionDragMode;
    private Canvas? _boxSelectionCanvas;
    private Rectangle? _boxSelectionRectangle;
    private Point _boxSelectionStart;
    private Rect? _selectedBoxRegion;
    private Rect _boxSelectionOriginalRegion;
    private int _boxSelectionPageNumber;
    private ResizeHandle _boxSelectionResizeHandle;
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
    private bool _isEditingCoverBorder;
    private double _highlightOpacityPercent = 41.2;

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

    private Popup? _selectedMarkupColorPopup;
    private HslColorSpectrumControl? _selectedMarkupColorSpectrum;
    private SelectedMarkupColorTarget _selectedMarkupColorTarget = SelectedMarkupColorTarget.Primary;
    private bool _isSyncingSelectedMarkupColorPicker;
    private bool _selectionColorUndoRecorded;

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
    private bool SelectionOverlayEnabled =>
        _activeTool is EditorTool.Select or EditorTool.TextSelect or EditorTool.BoxSelect;
    private Cursor SelectionToolCursor => _activeTool switch
    {
        EditorTool.TextSelect => Cursors.IBeam,
        EditorTool.BoxSelect => Cursors.Cross,
        _ => Cursors.Arrow
    };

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
    public event Action<string, int>? SnapshotSourceRequested;

    public PdfDocumentView(string filePath)
    {
        InitializeComponent();
        SnapshotLibraryPanel.OpenSourceRequested += SnapshotLibraryPanel_OpenSourceRequested;
        InitializeSelectedMarkupColorPopup();
        InitializeSelectionActionPopup();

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

    private async void PdfDocumentView_Loaded(object sender, RoutedEventArgs e)
    {
        AttachDpiChangeListener();

        if (_session != null || _isDisposed)
            return;

        _activeRenderDpi = GetEffectiveRenderDpi();
        SetBusy(true, "Opening PDF and preparing continuous pages...");

        double? initialFitZoom = null;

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

            _currentPage = Math.Clamp(
                ThemeManager.GetLastPage(FilePath),
                1,
                session.PageCount);

            // Build the initial page geometry and allow WPF to realize the actual
            // reader viewport before calculating a page-fit zoom.
            var dimensions = await Task.Run(() => ReadPageDimensions(session));
            SetPageGeometry(dimensions);

            await Dispatcher.InvokeAsync(() =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            }, DispatcherPriority.Loaded);

            await NavigateToPageAsync(_currentPage, smooth: false);
            var firstPage = await EnsurePageRenderedAsync(_currentPage);
            if (firstPage == null)
                throw new InvalidDataException("The first visible page could not be rendered.");

            // The first bitmap ensures the ScrollViewer and its virtualizing panel
            // have completed layout. Fit now, then rebuild page geometry and rerender
            // before dismissing the loading overlay so no incorrectly scaled frame
            // is left visible to the user.
            var zoomBeforeInitialFit = session.Zoom;
            await Dispatcher.InvokeAsync(() =>
            {
                PageScrollViewer.UpdateLayout();
                PdfPagesItemsControl.UpdateLayout();
            }, DispatcherPriority.ApplicationIdle);

            initialFitZoom = await FitPageOnOpenAsync(session, _currentPage);

            if (Math.Abs(session.Zoom - zoomBeforeInitialFit) >= 0.001)
            {
                ClearPageBitmapCache();

                dimensions = await Task.Run(() => ReadPageDimensions(session));
                SetPageGeometry(dimensions);

                await Dispatcher.InvokeAsync(() =>
                {
                    PdfPagesItemsControl.UpdateLayout();
                    PageScrollViewer.UpdateLayout();
                }, DispatcherPriority.Loaded);

                await NavigateToPageAsync(_currentPage, smooth: false);
                firstPage = await EnsurePageRenderedAsync(_currentPage);

                if (firstPage == null)
                    throw new InvalidDataException("The fitted first page could not be rendered.");
            }

            InitialLoadingOverlay.Visibility = Visibility.Collapsed;
            UpdateCurrentPageToolbar();
            SetBusy(false, "PDF opened · Continuous scroll · Offline");
            if (initialFitZoom.HasValue)
            {
                ReaderStatusText.Text = $"PDF opened · Fit Page {initialFitZoom.Value:P0}";
            }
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
        Interlocked.Increment(ref _scannedBannerCheckGeneration);
        ScannedPdfBanner.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------------
    // Contextual highlight controls
    // ---------------------------------------------------------------------

    // ---------------------------------------------------------------------
    // Contextual cover controls
    // ---------------------------------------------------------------------

    // ---------------------------------------------------------------------
    // Contextual pen controls
    // ---------------------------------------------------------------------

    // ---------------------------------------------------------------------
    // Drawing tools
    // ---------------------------------------------------------------------

    // ---------------------------------------------------------------------
    // Selection layer: move, resize and reshape any existing mark
    // ---------------------------------------------------------------------

    // ---------------------------------------------------------------------
    // Markup layer management and undo history
    // ---------------------------------------------------------------------

    // ---------------------------------------------------------------------
    // Saving
    // ---------------------------------------------------------------------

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

    // ---------------------------------------------------------------------
    // Display and visual state
    // ---------------------------------------------------------------------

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
        var hasSelectedMarkup = !_isBusy &&
            _activeTool == EditorTool.Select &&
            HasSelectedMarkupOnPage(_currentPage);
        DeleteSelectedMarkupButton.IsEnabled = hasSelectedMarkup;
        UpdateSelectionActionBar(hasSelectedMarkup);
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
