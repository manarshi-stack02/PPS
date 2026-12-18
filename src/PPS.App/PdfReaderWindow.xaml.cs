using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PPS.PdfEngine;

namespace PPS.App;

public partial class PdfReaderWindow : Window
{
    private readonly string _filePath;
    private PdfDocumentSession? _session;
    private int _currentPage = 1;
    private bool _isBusy;

    public PdfReaderWindow(string filePath)
    {
        InitializeComponent();

        _filePath = Path.GetFullPath(filePath);
        DocumentNameText.Text = Path.GetFileName(_filePath);
        Title = $"{Path.GetFileName(_filePath)} — PPS PDF Reader";

        Loaded += PdfReaderWindow_Loaded;
        Closed += PdfReaderWindow_Closed;
    }

    private async void PdfReaderWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await OpenDocumentAsync();
    }

    private async Task OpenDocumentAsync()
    {
        SetBusy(true, "Opening PDF and rendering first page...");

        try
        {
            var result = await Task.Run(() =>
            {
                var session = new PdfDocumentSession(_filePath);

                try
                {
                    var page = session.RenderPage(1);
                    return (Session: session, Page: page);
                }
                catch
                {
                    session.Dispose();
                    throw;
                }
            });

            _session = result.Session;
            _currentPage = 1;
            DisplayPage(result.Page);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"PPS could not read this PDF.\n\n{ex.Message}",
                "PPS - PDF Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Close();
        }
        finally
        {
            SetBusy(false, _session == null ? "Unable to open PDF." : "PDF opened successfully · Offline");
        }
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
        if (_session == null || _isBusy || pageNumber < 1 || pageNumber > _session.PageCount)
            return;

        var session = _session;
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
            SetBusy(false, "PDF opened successfully · Offline");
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
        if (_session == null || _isBusy)
            return;

        var session = _session;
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
            SetBusy(false, "PDF opened successfully · Offline");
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
        PageImage.Source = bitmap;

        PageIndicatorText.Text = $"Page {page.PageNumber} of {_session?.PageCount ?? 0}";
        ZoomText.Text = $"{(_session?.Zoom ?? 1.0):P0}";
        PreviousPageButton.IsEnabled = page.PageNumber > 1;
        NextPageButton.IsEnabled = page.PageNumber < (_session?.PageCount ?? 0);
        ReaderStatusText.Text = $"{page.PixelWidth:N0} × {page.PixelHeight:N0} px · Offline PDF rendering";
    }

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;
        PreviousPageButton.IsEnabled = !busy && _currentPage > 1;
        NextPageButton.IsEnabled = !busy && _currentPage < (_session?.PageCount ?? 0);
        ZoomOutButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) > PdfDocumentSession.MinimumZoom;
        ZoomInButton.IsEnabled = !busy && (_session?.Zoom ?? 1.0) < PdfDocumentSession.MaximumZoom;
        ReaderStatusText.Text = status;
    }

    private void ShowReaderError(string heading, Exception exception)
    {
        MessageBox.Show(
            this,
            $"{heading}\n\n{exception.Message}",
            "PPS - PDF Reader",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void PdfReaderWindow_Closed(object? sender, EventArgs e)
    {
        _session?.Dispose();
        _session = null;
    }
}
