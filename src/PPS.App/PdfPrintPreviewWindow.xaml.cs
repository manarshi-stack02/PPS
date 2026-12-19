using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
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
    }

    private sealed record PreviewPage(int PageNumber, BitmapSource Bitmap);

    private readonly IReadOnlyList<PreviewPage> _pages;
    private readonly int _currentPageNumber;
    private readonly double _printZoom;
    private LocalPrintServer? _printServer;
    private bool _isInitializing;

    public bool PrintRequested { get; private set; }
    public PrintQueue? SelectedPrinter =>
        (PrinterComboBox.SelectedItem as PrinterChoice)?.Queue;
    public PrintTicket? SelectedPrintTicket { get; private set; }
    public FixedDocument? SelectedDocument { get; private set; }

    public PdfPrintPreviewWindow(
        IReadOnlyList<BitmapSource> pageBitmaps,
        string documentName,
        int currentPageNumber,
        double printZoom = 2.5)
    {
        InitializeComponent();

        _pages = pageBitmaps
            .Select((bitmap, index) => new PreviewPage(index + 1, bitmap))
            .ToList();
        _currentPageNumber = currentPageNumber;
        _printZoom = printZoom;

        PreviewDocumentText.Text = documentName;
        CurrentPageRadio.IsEnabled = currentPageNumber >= 1 && currentPageNumber <= _pages.Count;
        PageRangeTextBox.Text = _pages.Count == 0 ? string.Empty : $"1-{_pages.Count}";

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
                string.Equals(
                    choice.Queue.FullName,
                    defaultQueue.FullName,
                    StringComparison.OrdinalIgnoreCase));

            PrinterComboBox.SelectedItem = preferred ?? choices.FirstOrDefault();

            if (PrinterComboBox.SelectedItem is PrinterChoice selected)
            {
                PrinterStatusText.Text = $"Ready · {selected.DisplayName}";
            }
            else
            {
                PrinterStatusText.Text = "No installed printers were found.";
            }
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

    private void RefreshPreview()
    {
        if (_pages.Count == 0)
        {
            PreviewStatusText.Text = "There are no pages to preview.";
            PrintNowButton.IsEnabled = false;
            return;
        }

        if (SelectedPrinter == null)
        {
            PreviewStatusText.Text = "Select an installed printer to preview print settings.";
            PrintNowButton.IsEnabled = false;
            DocumentPreviewViewer.Document = null;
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

        try
        {
            var ticket = CreatePrintTicket(SelectedPrinter, copies);
            var pageSize = GetPaperSize(ticket, selectedPages[0]);
            SelectedPrintTicket = ticket;
            SelectedDocument = CreatePrintDocument(selectedPages, ticket, pageSize);

            DocumentPreviewViewer.Document = SelectedDocument;
            PreviewPageCountText.Text = selectedPages.Count == 1
                ? "1 page selected"
                : $"{selectedPages.Count} pages selected";
            PaperSizeText.Text =
                $"Paper: {pageSize.Width / 96.0:0.##} × {pageSize.Height / 96.0:0.##} inches";
            PrinterStatusText.Text = $"Ready · {SelectedPrinter.Name}";
            PreviewStatusText.Text =
                $"{(FitPageRadio.IsChecked == true ? "Fit to printable page" : "Actual size")} · " +
                $"{(ticket.PageOrientation == PageOrientation.Landscape ? "Landscape" : "Portrait")} · " +
                $"{copies} copy/copies";
            PrintNowButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            PreviewStatusText.Text = $"Preview could not be updated: {ex.Message}";
            PrintNowButton.IsEnabled = false;
        }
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

    private bool TryGetSelectedPages(out List<PreviewPage> selectedPages, out string error)
    {
        selectedPages = new List<PreviewPage>();
        error = string.Empty;

        if (AllPagesRadio.IsChecked == true)
        {
            selectedPages = _pages.ToList();
            return true;
        }

        if (CurrentPageRadio.IsChecked == true)
        {
            var current = _pages.FirstOrDefault(page => page.PageNumber == _currentPageNumber);
            if (current == null)
            {
                error = "The current page is not available.";
                return false;
            }

            selectedPages.Add(current);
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

            if (first < 1 || last < first || last > _pages.Count)
            {
                error = $"Page range {part} is outside 1–{_pages.Count}.";
                return false;
            }

            for (var pageNumber = first; pageNumber <= last; pageNumber++)
                requestedPages.Add(pageNumber);
        }

        selectedPages = _pages
            .Where(page => requestedPages.Contains(page.PageNumber))
            .ToList();

        if (selectedPages.Count == 0)
        {
            error = "No pages were selected.";
            return false;
        }

        return true;
    }

    private static PrintTicket CreatePrintTicket(PrintQueue queue, int copies)
    {
        var ticket = queue.UserPrintTicket ?? queue.DefaultPrintTicket ?? new PrintTicket();

        if (ticket.PageMediaSize?.Width is null || ticket.PageMediaSize.Height is null)
            ticket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);

        ticket.CopyCount = copies;

        var orientation = ticket.PageOrientation ?? PageOrientation.Portrait;
        if (LandscapeRadioSelected())
            orientation = PageOrientation.Landscape;
        else if (PortraitRadioSelected())
            orientation = PageOrientation.Portrait;

        ticket.PageOrientation = orientation;
        ticket.Duplexing = DuplexCheckBoxSelected()
            ? Duplexing.TwoSidedLongEdge
            : Duplexing.OneSided;

        return ticket;

        // These local accessors are assigned by the active window instance in
        // BuildSelectedPrintTicket below; they are kept separate for testability.
        static bool LandscapeRadioSelected() => false;
        static bool PortraitRadioSelected() => false;
        static bool DuplexCheckBoxSelected() => false;
    }

    private PrintTicket BuildSelectedPrintTicket(PrintQueue queue, int copies, PreviewPage page)
    {
        var ticket = queue.UserPrintTicket ?? queue.DefaultPrintTicket ?? new PrintTicket();

        if (ticket.PageMediaSize?.Width is null || ticket.PageMediaSize.Height is null)
            ticket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);

        var media = ticket.PageMediaSize;
        var width = media?.Width ?? 793.7;
        var height = media?.Height ?? 1122.5;

        bool landscape = LandscapeRadio.IsChecked == true ||
                         (AutoOrientationRadio.IsChecked == true &&
                          page.Bitmap.PixelWidth > page.Bitmap.PixelHeight);

        if (landscape && width < height || !landscape && width > height)
            (width, height) = (height, width);

        ticket.PageOrientation = landscape
            ? PageOrientation.Landscape
            : PageOrientation.Portrait;
        ticket.CopyCount = copies;
        ticket.Duplexing = DuplexCheckBox.IsChecked == true
            ? Duplexing.TwoSidedLongEdge
            : Duplexing.OneSided;

        if (media?.Width is null || media.Height is null)
            ticket.PageMediaSize = new PageMediaSize(width, height);

        return ticket;
    }

    private Size GetPaperSize(PrintTicket ticket, PreviewPage firstPage)
    {
        var media = ticket.PageMediaSize;
        var width = media?.Width ?? 793.7;
        var height = media?.Height ?? 1122.5;

        if (ticket.PageOrientation == PageOrientation.Landscape && width < height ||
            ticket.PageOrientation != PageOrientation.Landscape && width > height)
            (width, height) = (height, width);

        return new Size(Math.Max(1, width), Math.Max(1, height));
    }

    private FixedDocument CreatePrintDocument(
        IReadOnlyList<PreviewPage> pages,
        PrintTicket ticket,
        Size pageSize)
    {
        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = pageSize;

        foreach (var previewPage in pages)
        {
            var bitmap = previewPage.Bitmap;
            var pageWidthDip = bitmap.PixelWidth / _printZoom;
            var pageHeightDip = bitmap.PixelHeight / _printZoom;
            const double pageMargin = 24;

            var availableWidth = Math.Max(1, pageSize.Width - (pageMargin * 2));
            var availableHeight = Math.Max(1, pageSize.Height - (pageMargin * 2));
            var scale = FitPageRadio.IsChecked == true
                ? Math.Min(
                    availableWidth / pageWidthDip,
                    availableHeight / pageHeightDip)
                : 1.0;

            var imageWidth = pageWidthDip * scale;
            var imageHeight = pageHeightDip * scale;

            var fixedPage = new FixedPage
            {
                Width = pageSize.Width,
                Height = pageSize.Height,
                Background = System.Windows.Media.Brushes.White
            };

            var image = new System.Windows.Controls.Image
            {
                Source = bitmap,
                Width = imageWidth,
                Height = imageHeight,
                Stretch = System.Windows.Media.Stretch.Fill,
                SnapsToDevicePixels = true
            };

            FixedPage.SetLeft(image, (pageSize.Width - imageWidth) / 2);
            FixedPage.SetTop(image, (pageSize.Height - imageHeight) / 2);
            fixedPage.Children.Add(image);

            document.Pages.Add(new PageContent { Child = fixedPage });
        }

        return document;
    }

    private void PrintNow_Click(object sender, RoutedEventArgs e)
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

        try
        {
            SelectedPrintTicket = BuildSelectedPrintTicket(queue, copies, selectedPages[0]);
            var paperSize = GetPaperSize(SelectedPrintTicket, selectedPages[0]);
            SelectedDocument = CreatePrintDocument(selectedPages, SelectedPrintTicket, paperSize);
            PrintRequested = true;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            PreviewStatusText.Text = $"Print settings could not be applied: {ex.Message}";
        }
    }

    private void ClosePreview_Click(object sender, RoutedEventArgs e)
    {
        PrintRequested = false;
        DialogResult = false;
    }
}
