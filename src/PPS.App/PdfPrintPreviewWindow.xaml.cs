using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Printing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PPS.App;

public partial class PdfPrintPreviewWindow : Window
{
    private sealed class PrinterChoice
    {
        public PrintQueue Queue { get; }
        public string DisplayName { get; }

        public PrinterChoice(PrintQueue queue)
        {
            Queue = queue;
            DisplayName = queue.Name;
        }

        // Keep the selected ComboBox item readable even when a WPF template
        // falls back to rendering the item object instead of DisplayMemberPath.
        public override string ToString() => DisplayName;
    }

    private sealed record PreviewPage(int PageNumber, Size PageSize, BitmapSource Bitmap);

    private readonly IReadOnlyList<Size> _pageSizes;
    private readonly int _currentPageNumber;
    private readonly Func<IReadOnlyList<int>, double, CancellationToken, Task<IReadOnlyDictionary<int, BitmapSource>>> _renderPagesAsync;
    private readonly double _previewZoom;
    private readonly double _printZoom;
    private readonly List<PreviewPage> _previewPages = [];
    private readonly CancellationTokenSource _lifetimeCancellation = new();

    private CancellationTokenSource? _previewCancellation;
    private LocalPrintServer? _printServer;
    private int _previewGeneration;
    private bool _isInitializing;

    public bool PrintRequested { get; private set; }
    public PrintQueue? SelectedPrinter =>
        (PrinterComboBox.SelectedItem as PrinterChoice)?.Queue;
    public PrintTicket? SelectedPrintTicket { get; private set; }
    public FixedDocument? SelectedDocument { get; private set; }

    public PdfPrintPreviewWindow(
        IReadOnlyList<Size> pageSizes,
        string documentName,
        int currentPageNumber,
        Func<IReadOnlyList<int>, double, CancellationToken, Task<IReadOnlyDictionary<int, BitmapSource>>> renderPagesAsync,
        double previewZoom = 0.75,
        double printZoom = 2.5)
    {
        InitializeComponent();

        _pageSizes = pageSizes ?? throw new ArgumentNullException(nameof(pageSizes));
        _renderPagesAsync = renderPagesAsync ?? throw new ArgumentNullException(nameof(renderPagesAsync));
        _currentPageNumber = currentPageNumber;
        _previewZoom = Math.Clamp(previewZoom, 0.25, 1.0);
        _printZoom = Math.Clamp(printZoom, 1.0, 4.0);

        PreviewDocumentText.Text = documentName;
        CurrentPageRadio.IsEnabled = currentPageNumber >= 1 && currentPageNumber <= _pageSizes.Count;
        PageRangeTextBox.Text = _pageSizes.Count == 0 ? string.Empty : $"1-{_pageSizes.Count}";

        Loaded += PdfPrintPreviewWindow_Loaded;
    }

    private void PdfPrintPreviewWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        LoadInstalledPrinters();
        _isInitializing = false;

        RefreshPreview();
    }

    private void LoadInstalledPrinters()
    {
        try
        {
            _printServer = new LocalPrintServer();
            var defaultQueue = _printServer.DefaultPrintQueue;
            var choices = _printServer.GetPrintQueues()
                .OrderBy(queue => queue.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(queue => new PrinterChoice(queue))
                .ToList();

            PrinterComboBox.ItemsSource = choices;

            var preferred = choices.FirstOrDefault(choice =>
                defaultQueue != null &&
                string.Equals(choice.Queue.FullName, defaultQueue.FullName, StringComparison.OrdinalIgnoreCase));

            PrinterComboBox.SelectedItem = preferred ?? choices.FirstOrDefault();
            PrinterStatusText.Text = PrinterComboBox.SelectedItem is PrinterChoice selected
                ? $"Ready · {selected.DisplayName}"
                : "No installed printers were found.";
        }
        catch (Exception ex)
        {
            PrinterStatusText.Text = "Could not load installed printers.";
            PreviewStatusText.Text = ex.Message;
        }
    }

    private void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded)
            return;

        PageRangeTextBox.IsEnabled = PageRangeRadio.IsChecked == true;
        RefreshPreview();
    }

    private void Settings_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || !IsLoaded)
            return;

        RefreshPreview();
    }

    private void Settings_Changed(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing || !IsLoaded)
            return;

        RefreshPreview();
    }

    private void CopiesTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(character => !char.IsDigit(character));
    }

    private async void RefreshPreview()
    {
        _previewCancellation?.Cancel();
        ReleasePreviewBitmaps();
        var generation = Interlocked.Increment(ref _previewGeneration);

        if (_pageSizes.Count == 0)
        {
            PreviewStatusText.Text = "There are no pages to preview.";
            PrintNowButton.IsEnabled = false;
            return;
        }

        if (SelectedPrinter == null)
        {
            PreviewStatusText.Text = "Select an installed printer to preview print settings.";
            PrintNowButton.IsEnabled = false;
            return;
        }

        if (!TryGetCopies(out var copies))
        {
            PreviewStatusText.Text = "Enter a valid number of copies (1–999).";
            PrintNowButton.IsEnabled = false;
            return;
        }

        if (!TryGetSelectedPages(out var selectedPages, out var pageError))
        {
            PreviewStatusText.Text = pageError;
            PrintNowButton.IsEnabled = false;
            return;
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        _previewCancellation = cancellation;
        PrintNowButton.IsEnabled = false;
        PreviewStatusText.Text = $"Rendering {selectedPages.Count} selected page(s) at lightweight preview quality…";

        try
        {
            var bitmaps = await _renderPagesAsync(selectedPages, _previewZoom, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _previewGeneration) || !IsLoaded)
                return;

            foreach (var pageNumber in selectedPages)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!bitmaps.TryGetValue(pageNumber, out var bitmap))
                    throw new InvalidOperationException($"Preview rendering did not return page {pageNumber}.");

                _previewPages.Add(new PreviewPage(pageNumber, _pageSizes[pageNumber - 1], bitmap));
            }

            var ticket = BuildSelectedPrintTicket(SelectedPrinter, copies, selectedPages[0]);
            SelectedDocument = CreatePrintDocument(_previewPages, ticket, _previewZoom);
            SelectedPrintTicket = ticket;
            DocumentPreviewViewer.Document = SelectedDocument;

            PreviewPageCountText.Text = selectedPages.Count == 1
                ? "1 page selected"
                : $"{selectedPages.Count} pages selected";

            var firstPageSize = GetPaperSize(ticket, selectedPages[0]);
            var pageSizes = selectedPages.Select(number => GetPaperSize(ticket, number)).ToArray();
            var hasMixedSizes = pageSizes.Any(size =>
                Math.Abs(size.Width - firstPageSize.Width) > 1 ||
                Math.Abs(size.Height - firstPageSize.Height) > 1);
            PaperSizeText.Text = hasMixedSizes
                ? "Paper: Mixed page sizes"
                : $"Paper: {firstPageSize.Width / 96.0:0.##} × {firstPageSize.Height / 96.0:0.##} inches";

            PrinterStatusText.Text = $"Ready · {SelectedPrinter.Name}";
            var hasMixedOrientations = pageSizes
                .Select(size => size.Width >= size.Height)
                .Distinct()
                .Count() > 1;
            var orientationText = hasMixedOrientations
                ? "Mixed orientation"
                : firstPageSize.Width >= firstPageSize.Height ? "Landscape" : "Portrait";

            PreviewStatusText.Text =
                $"{(FitPageRadio.IsChecked == true ? "Fit to printable page" : "Actual size")} · " +
                $"{orientationText} · {copies} copy/copies";
            PrintNowButton.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            // A newer page range or setting replaced this preview.
        }
        catch (Exception ex)
        {
            if (generation == Volatile.Read(ref _previewGeneration))
            {
                PreviewStatusText.Text = $"Preview could not be updated: {ex.Message}";
                PrintNowButton.IsEnabled = false;
            }
        }
        finally
        {
            if (ReferenceEquals(_previewCancellation, cancellation))
                _previewCancellation = null;

            cancellation.Dispose();
        }
    }

    private void ReleasePreviewBitmaps()
    {
        DocumentPreviewViewer.Document = null;
        SelectedDocument = null;
        SelectedPrintTicket = null;

        // BitmapSource does not expose Dispose; clear WPF and collection references
        // so the previous page rasters can be reclaimed after a range change.
        _previewPages.Clear();
    }

    private bool TryGetCopies(out int copies)
    {
        return int.TryParse(
                   CopiesTextBox.Text,
                   NumberStyles.None,
                   CultureInfo.InvariantCulture,
                   out copies) &&
               copies is >= 1 and <= 999;
    }

    private bool TryGetSelectedPages(out List<int> selectedPages, out string error)
    {
        selectedPages = [];
        error = string.Empty;

        if (AllPagesRadio.IsChecked == true)
        {
            selectedPages = Enumerable.Range(1, _pageSizes.Count).ToList();
            return true;
        }

        if (CurrentPageRadio.IsChecked == true)
        {
            if (_currentPageNumber < 1 || _currentPageNumber > _pageSizes.Count)
            {
                error = "The current page is not available.";
                return false;
            }

            selectedPages.Add(_currentPageNumber);
            return true;
        }

        var requestedPages = new SortedSet<int>();
        var parts = PageRangeTextBox.Text.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length == 0)
        {
            error = "Enter a page range, for example 1-3, 5.";
            return false;
        }

        foreach (var part in parts)
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            if (range.Length is < 1 or > 2 ||
                !int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first))
            {
                error = $"Invalid page range: {part}";
                return false;
            }

            var last = first;
            if (range.Length == 2 &&
                !int.TryParse(range[1], NumberStyles.None, CultureInfo.InvariantCulture, out last))
            {
                error = $"Invalid page range: {part}";
                return false;
            }

            if (first < 1 || last < first || last > _pageSizes.Count)
            {
                error = $"Page range {part} is outside 1–{_pageSizes.Count}.";
                return false;
            }

            for (var pageNumber = first; pageNumber <= last; pageNumber++)
                requestedPages.Add(pageNumber);
        }

        selectedPages = requestedPages.ToList();
        if (selectedPages.Count == 0)
        {
            error = "No pages were selected.";
            return false;
        }

        return true;
    }

    private PrintTicket BuildSelectedPrintTicket(PrintQueue queue, int copies, int firstSelectedPage)
    {
        var ticket = queue.UserPrintTicket ?? queue.DefaultPrintTicket ?? new PrintTicket();
        var firstPageSize = GetPaperSize(ticket, firstSelectedPage);

        // The first page sets the job ticket; FixedPage dimensions below carry the
        // actual individual page size for every subsequent page in a mixed-size PDF.
        ticket.PageMediaSize = new PageMediaSize(firstPageSize.Width, firstPageSize.Height);
        ticket.PageOrientation = firstPageSize.Width >= firstPageSize.Height
            ? PageOrientation.Landscape
            : PageOrientation.Portrait;
        ticket.CopyCount = copies;
        ticket.Duplexing = DuplexCheckBox.IsChecked == true
            ? Duplexing.TwoSidedLongEdge
            : Duplexing.OneSided;

        return ticket;
    }

    private Size GetPaperSize(PrintTicket ticket, int pageNumber)
    {
        var sourceSize = _pageSizes[pageNumber - 1];
        var landscape = LandscapeRadio.IsChecked == true ||
                        (AutoOrientationRadio.IsChecked == true &&
                         sourceSize.Width > sourceSize.Height);

        var width = sourceSize.Width;
        var height = sourceSize.Height;
        if (landscape && width < height || !landscape && width > height)
            (width, height) = (height, width);

        return new Size(Math.Max(1, width), Math.Max(1, height));
    }

    private FixedDocument CreatePrintDocument(
        IReadOnlyList<PreviewPage> pages,
        PrintTicket ticket,
        double bitmapZoom)
    {
        var document = new FixedDocument();
        var firstPageSize = pages.Count == 0
            ? new Size(816, 1056)
            : GetPaperSize(ticket, pages[0].PageNumber);
        document.DocumentPaginator.PageSize = firstPageSize;

        foreach (var previewPage in pages)
        {
            var pageSize = GetPaperSize(ticket, previewPage.PageNumber);
            var bitmap = previewPage.Bitmap;
            var pageWidthDip = bitmap.PixelWidth / bitmapZoom;
            var pageHeightDip = bitmap.PixelHeight / bitmapZoom;
            const double pageMargin = 24;

            var availableWidth = Math.Max(1, pageSize.Width - (pageMargin * 2));
            var availableHeight = Math.Max(1, pageSize.Height - (pageMargin * 2));
            var scale = FitPageRadio.IsChecked == true
                ? Math.Min(
                    availableWidth / Math.Max(1, pageWidthDip),
                    availableHeight / Math.Max(1, pageHeightDip))
                : 1.0;

            var imageWidth = pageWidthDip * scale;
            var imageHeight = pageHeightDip * scale;
            var fixedPage = new FixedPage
            {
                Width = pageSize.Width,
                Height = pageSize.Height,
                Background = Brushes.White
            };

            var image = new Image
            {
                Source = bitmap,
                Width = imageWidth,
                Height = imageHeight,
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            FixedPage.SetLeft(image, (pageSize.Width - imageWidth) / 2);
            FixedPage.SetTop(image, (pageSize.Height - imageHeight) / 2);
            fixedPage.Children.Add(image);

            document.Pages.Add(new PageContent { Child = fixedPage });
        }

        return document;
    }

    private async void PrintNow_Click(object sender, RoutedEventArgs e)
    {
        var queue = SelectedPrinter;
        if (queue == null)
        {
            PreviewStatusText.Text = "Select a printer before printing.";
            return;
        }

        if (!TryGetCopies(out var copies))
        {
            PreviewStatusText.Text = "Enter a valid number of copies (1–999).";
            return;
        }

        if (!TryGetSelectedPages(out var selectedPages, out var error))
        {
            PreviewStatusText.Text = error;
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        try
        {
            PrintNowButton.IsEnabled = false;
            PreviewStatusText.Text = $"Rendering {selectedPages.Count} selected page(s) at 240 DPI for printing…";
            ReleasePreviewBitmaps();

            var printBitmaps = await _renderPagesAsync(
                selectedPages,
                _printZoom,
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            var printPages = new List<PreviewPage>(selectedPages.Count);
            foreach (var pageNumber in selectedPages)
            {
                if (!printBitmaps.TryGetValue(pageNumber, out var bitmap))
                    throw new InvalidOperationException($"Print rendering did not return page {pageNumber}.");

                printPages.Add(new PreviewPage(pageNumber, _pageSizes[pageNumber - 1], bitmap));
            }

            SelectedPrintTicket = BuildSelectedPrintTicket(queue, copies, selectedPages[0]);
            SelectedDocument = CreatePrintDocument(printPages, SelectedPrintTicket, _printZoom);
            PrintRequested = true;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            PreviewStatusText.Text = "Printing cancelled.";
            PrintNowButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            PreviewStatusText.Text = $"Print pages could not be prepared: {ex.Message}";
            PrintNowButton.IsEnabled = true;
        }
    }

    private void ClosePreview_Click(object sender, RoutedEventArgs e)
    {
        PrintRequested = false;
        DialogResult = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetimeCancellation.Cancel();
        _previewCancellation?.Cancel();
        DocumentPreviewViewer.Document = null;
        _previewPages.Clear();

        if (!PrintRequested)
            SelectedDocument = null;

        _previewCancellation = null;
        _printServer?.Dispose();
        _lifetimeCancellation.Dispose();
        base.OnClosed(e);
    }
}
